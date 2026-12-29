using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;

namespace IPhoneBridge.Windows;

public sealed record ReceivedFile(string Name, string? SizeDescription, DateTime Time, string? Details = null, string? FilePath = null);
public sealed record TransferProgress(string Name, long Received, long? Total, int Index, int Count, bool Saved);

public sealed partial class LocalTransferServer
{
    private const long MaxFileBytes = 2L * 1024 * 1024 * 1024;
    private const long MultipartOverhead = 1024 * 1024;
    private const int MaxSessions = 32;
    private const int MaxUploads = 4;
    private const string SessionHeader = "X-Session-Key";
    private const string TransferHeader = "X-Transfer-Id";
    private const string FileTooLarge = "單一表單檔案不可超過 2 GiB。";
    private const string NativeFileTooLarge = "單一檔案不可超過 64 GiB。";
    private const string InvalidUpload = "未收到完整的檔案，請重新傳送。";
    private const string SessionExpired = "配對已失效，請重新掃描電腦上的 QR Code。";

    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _gate = new();
    private readonly Dictionary<string, Session> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AttemptWindow> _attempts = new();
    private volatile WebApplication? _app;
    private volatile string _theme = "clean";
    private int _activeUploads;

    public event Action<ReceivedFile>? FileReceived;
    public event Action<int>? ActiveUploadsChanged;
    public event Action<TransferProgress>? UploadProgress;
    public event Action<int>? ConnectedDevicesChanged;
    public event Action<string>? TransferFailed;
    public SharedFileStore Shares { get; }
    public bool IsRunning => _app is not null;

    public void SetTheme(string theme)
    {
        _theme = theme is "clean" or "studio" or "warm" or "gba" ? theme : "clean";
    }

    public async Task<IReadOnlyList<string>> StartAsync(string destination, string pairingCode,
        IReadOnlyList<IPAddress> addresses, string theme, FolderLayout layout = FolderLayout.Flat, BridgeTls? tls = null)
    {
        await _lifecycle.WaitAsync();
        try
        {
            if (_app is not null) throw new InvalidOperationException("接收服務已經啟動。");
            if (addresses.Count == 0) throw new InvalidOperationException("找不到可用的網路位址。");
            if (pairingCode.Length != 8 || !pairingCode.All(char.IsAsciiDigit))
                throw new ArgumentException("連線碼須為 8 位數字。", nameof(pairingCode));

            tls?.Validate(addresses.Count == 1 ? addresses[0] : null);
            var folder = Path.TrimEndingDirectorySeparator(Directory.CreateDirectory(Path.GetFullPath(destination)).FullName);
            _layout = layout;
            SetTheme(theme);
            var mobilePage = ReadMobilePage();
            var icon = ReadIcon();
            var port = FindAvailablePort();
            var scheme = tls is null ? "http" : "https";
            var urls = tls is null ? addresses.Select(address => $"http://{address}:{port}/").ToArray()
                                   : new[] { $"https://{tls.Host}:{port}/" };

            // Do not load appsettings.json or additional listening endpoints from the EXE's directory.
            var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
                ApplicationName = typeof(LocalTransferServer).Assembly.GetName().Name,
                EnvironmentName = "Production",
            });
            builder.Services.AddRoutingCore();
            builder.WebHost.UseKestrelCore();
            if (tls is not null) builder.WebHost.UseKestrelHttpsConfiguration();
            builder.WebHost.ConfigureKestrel(options =>
            {
                options.AddServerHeader = false;
                options.Limits.MaxRequestBodySize = 4096; // Raised only for authenticated uploads.
                options.Limits.MaxConcurrentConnections = 64;
                foreach (var address in addresses)
                    options.Listen(address, port, listen =>
                    {
                        if (tls is not null) listen.UseHttps(tls.Certificate);
                    });
            });

            var app = builder.Build();
            try
            {
                app.Use(async (context, next) =>
                {
                    var headers = context.Response.Headers;
                    headers.CacheControl = "no-store";
                    headers["Referrer-Policy"] = "strict-origin";
                    headers.XContentTypeOptions = "nosniff";
                    var ancestors = context.Request.Path == "/api/download" ? "'self'" : "'none'";
                    headers.ContentSecurityPolicy = $"default-src 'none'; base-uri 'none'; frame-ancestors {ancestors}; " +
                        "form-action 'self'; frame-src 'self'; connect-src 'self'; img-src 'self' blob: data:; " +
                        "style-src 'unsafe-inline'; script-src 'unsafe-inline'";

                    // HTTPS uses the configured certificate name. HTTP uses the local LAN interface.
                    var authority = $"{tls?.Host ?? context.Connection.LocalIpAddress?.ToString()}:{port}";
                    var origin = context.Request.Headers.Origin;
                    if (context.Request.Scheme != scheme ||
                        !authority.Equals(context.Request.Host.Value, StringComparison.OrdinalIgnoreCase) ||
                        (origin.Count != 0 && !origin.ToString().Equals($"{scheme}://{authority}", StringComparison.OrdinalIgnoreCase)))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                    // Native background transfers use the standard Authorization header.
                    // Keep tokens out of URLs and reject ambiguous credentials.
                    if (context.Request.Headers.TryGetValue("Authorization", out var authorization))
                    {
                        string bearer = authorization.ToString();
                        if (context.Request.Headers.ContainsKey(SessionHeader) || bearer.Length != 71 ||
                            !bearer.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ||
                            !bearer[7..].All(char.IsAsciiHexDigit))
                        {
                            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                            return;
                        }
                        context.Request.Headers[SessionHeader] = bearer[7..];
                    }

                    // Reserve the entire write request, including authentication and form parsing.
                    // Polling never holds an auto-stop reservation or extends the idle timer.
                    var write = HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method);
                    lock (_gate)
                    {
                        if (_stopping || _app != app)
                        {
                            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                            return;
                        }
                        if (write) _inFlightWrites++;
                    }
                    try { await next(); }
                    finally
                    {
                        if (write)
                        {
                            lock (_gate) _inFlightWrites--;
                        }
                    }
                });

                IResult Page() => Results.Content(mobilePage, "text/html; charset=utf-8");
                app.MapGet("/", Page);
                app.MapGet("/index.html", Page);
                app.MapGet("/icon.png", () => Results.Bytes(icon, "image/png"));
                app.MapPost("/api/connect", (Func<HttpContext, Task<IResult>>)(context => ConnectAsync(context, pairingCode)));
                app.MapGet("/api/status", (HttpContext context) => GetSession(context) is { } session
                    ? Results.Ok(new { computer = Environment.MachineName, theme = _theme, autoStop = AutoStop, device = session.Name })
                    : Error(StatusCodes.Status401Unauthorized, SessionExpired));
                app.MapGet("/api/messages", ReadMessages);
                app.MapPost("/api/messages", (Func<HttpContext, Task<IResult>>)PostMessageAsync);
                app.MapDelete("/api/batch", AbandonBatch);
                app.MapGet("/api/receipt", (HttpContext context) =>
                {
                    var session = GetSession(context);
                    if (session is null) return Error(StatusCodes.Status401Unauthorized, SessionExpired);
                    return session.CheckTransfer(context.Request.Headers[TransferHeader].ToString(), folder, reserve: false)
                        ?? Results.NoContent();
                });
                app.MapPost("/api/disconnect", Disconnect);
                app.MapPost("/api/upload", (Func<HttpContext, Task<IResult>>)(context => UploadAsync(context, folder)));
                app.MapPost("/api/resume", (Func<HttpContext, Task<IResult>>)(context => ResumeAsync(context, folder)));
                app.MapPost("/api/chunk", (Func<HttpContext, Task<IResult>>)(context => UploadAsync(context, folder, chunk: true)));
                app.MapDelete("/api/resume", CancelResume);
                Shares.Map(app, context => GetSession(context)?.Revoked, TrackDownload);

                await app.StartAsync();
                _partialSweep = new System.Threading.Timer(SweepExpired, null, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(30));
                lock (_gate)
                {
                    _deviceNumber = 0;
                    _batchCompleted = false;
                    _stopping = false;
                    MarkActivity();
                    _app = app;
                }
                return urls;
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }
        catch
        {
            if (_app is null) Shares.Clear();
            throw;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync();
        try
        {
            var app = _app;
            if (app is null)
            {
                Shares.Clear();
                return;
            }
            _partialSweep?.Dispose();
            _partialSweep = null;
            Session[] sessions;
            lock (_gate)
            {
                _stopping = true;
                _app = null;
                sessions = _sessions.Values.ToArray();
                _sessions.Clear();
                _attempts.Clear();
            }
            Shares.Clear();
            foreach (var session in sessions) session.Revoke();
            ConnectedDevicesChanged?.Invoke(0);
            MessagesChanged?.Invoke();
            try { await app.StopAsync(); }
            finally { await app.DisposeAsync(); }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task<IResult> ConnectAsync(HttpContext context, string pairingCode)
    {
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (IsRateLimited(ip))
        {
            context.Response.Headers.RetryAfter = "60";
            return Error(StatusCodes.Status429TooManyRequests, "嘗試次數過多，請稍候一分鐘再試。");
        }
        if (!context.Request.HasJsonContentType()) return Error(400, "請輸入 8 位數連線碼。");

        ConnectRequest? request;
        try { request = await context.Request.ReadFromJsonAsync<ConnectRequest>(context.RequestAborted); }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
        {
            return Error(400, "無法讀取連線碼，請重新輸入。");
        }

        var code = request?.Code?.Trim() ?? string.Empty;
        if (code.Length != 8 || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(code), Encoding.UTF8.GetBytes(pairingCode)))
            return Error(StatusCodes.Status401Unauthorized, "連線碼不正確，請確認電腦顯示的 8 位數字。");

        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        Session? previous;
        Session current;
        lock (_gate)
        {
            if (!IsRunning || _stopping) return Error(StatusCodes.Status503ServiceUnavailable, "電腦已停止接收。");
            _attempts.Remove(ip);
            _sessions.Remove(context.Request.Headers[SessionHeader].ToString(), out previous);
            if (_sessions.Count >= MaxSessions)
                return Error(StatusCodes.Status429TooManyRequests, "配對已滿，請在電腦上停止接收後重新啟動。");
            current = new Session(this, DeviceName(context.Request.Headers.UserAgent.ToString(), ++_deviceNumber));
            _sessions.Add(token, current);
            MarkActivity();
            ConnectedDevicesChanged?.Invoke(_sessions.Count);
        }
        previous?.Revoke();
        if (previous is not null) MessagesChanged?.Invoke();
        return Results.Ok(new { token, computer = Environment.MachineName, theme = _theme, autoStop = AutoStop, device = current.Name });
    }

    private bool IsRateLimited(string ip)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            if (!_attempts.TryGetValue(ip, out var window) || window.Expires <= now)
            {
                foreach (var previous in _attempts.Where(entry => entry.Value.Expires <= now).Select(entry => entry.Key).ToArray())
                    _attempts.Remove(previous);
                if (_attempts.Count >= 512) return true;
                window = new AttemptWindow(now.AddMinutes(1), 0);
            }
            if (window.Count >= 5) return true;
            _attempts[ip] = window with { Count = window.Count + 1 };
            return false;
        }
    }

    private Session? GetSession(HttpContext context)
    {
        lock (_gate)
        {
            var session = _sessions.GetValueOrDefault(context.Request.Headers[SessionHeader].ToString());
            if (session is not null) session.LastSeen = DateTime.Now;
            return session;
        }
    }

    private IResult Disconnect(HttpContext context)
    {
        Session? session;
        lock (_gate)
        {
            if (!_sessions.Remove(context.Request.Headers[SessionHeader].ToString(), out session))
                return Error(StatusCodes.Status401Unauthorized, SessionExpired);
            ConnectedDevicesChanged?.Invoke(_sessions.Count);
        }
        session.Revoke();
        MessagesChanged?.Invoke();
        return Results.NoContent();
    }

    private sealed partial class Session
    {
        private readonly CancellationTokenSource _stop = new();
        private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
        private readonly List<(string Id, string Path, long Size)> _receipts = new();
        public CancellationToken Revoked { get; }
        public Session(LocalTransferServer owner, string name)
        {
            Name = name;
            _owner = owner;
            Revoked = _stop.Token;
        }

        public void Revoke()
        {
            _stop.Cancel();
            CleanupParts(revoke: true);
            _stop.Dispose();
        }

        // Check and reserve together so two simultaneous retries cannot both start writing.
        public IResult? CheckTransfer(string id, string folder, bool reserve, bool chunk = false)
        {
            if (id.Length == 0 && !chunk) return null; // Older clients do not send a transfer ID.
            if (id.Length != 32 || !id.All(char.IsAsciiHexDigitLower)) return Error(400, "傳送識別碼格式不正確。");
            lock (_pending)
            {
                if (Revoked.IsCancellationRequested) return Error(StatusCodes.Status401Unauthorized, SessionExpired);
                if (_pending.Contains(id)) return Error(StatusCodes.Status409Conflict, "電腦仍在處理此檔案，請稍後重試。");
                if (reserve && !chunk && _parts.ContainsKey(id))
                    return Error(StatusCodes.Status409Conflict, "此檔案正在分段傳送，請繼續原本的傳送。");
                var index = _receipts.FindIndex(item => item.Id == id);
                if (index >= 0)
                {
                    var receipt = _receipts[index];
                    if (ReceiptExists(folder, receipt.Path, receipt.Size))
                    {
                        var name = Path.GetFileName(receipt.Path);
                        return chunk
                            ? Results.Ok(new { name, size = receipt.Size, offset = receipt.Size, complete = true })
                            : Results.Ok(new { name, size = receipt.Size });
                    }
                    _receipts.RemoveAt(index);
                }
                if (reserve) _pending.Add(id);
                return null;
            }
        }

        public void Remember(string id, string path, long size)
        {
            if (id.Length == 0) return;
            lock (_pending)
            {
                if (_receipts.Count == 128) _receipts.RemoveAt(0);
                _receipts.Add((id, path, size));
            }
        }
    }

    private async Task<IResult> UploadAsync(HttpContext context, string folder, bool chunk = false)
    {
        var session = GetSession(context);
        if (session is null) return Error(StatusCodes.Status401Unauthorized, SessionExpired);
        var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        bool native = !chunk && context.Request.Headers["X-Native-Upload"] == "1" &&
            context.Request.Headers.ContainsKey("Authorization");
        long fileLimit = native ? MaxResumeBytes : MaxFileBytes;
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = chunk ? ChunkSize : fileLimit + MultipartOverhead;
        var id = context.Request.Headers[TransferHeader].ToString();
        if (session.CheckTransfer(id, folder, reserve: true, chunk) is { } response) return response;
        var revoked = session.Revoked;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, revoked);
        bool accepted;
        lock (_gate)
        {
            accepted = _activeUploads < MaxUploads;
            if (accepted)
            {
                _activeUploads++;
                TrackTransfer(session, started: true);
                ActiveUploadsChanged?.Invoke(_activeUploads);
            }
        }
        if (!accepted)
        {
            session.Release(id);
            return Error(StatusCodes.Status429TooManyRequests, "電腦正在接收其他檔案，請稍後重試。");
        }

        try
        {
            if (chunk) return await ReceiveChunkAsync(context, folder, session, id, cancellation.Token);
            return await ReceiveFileAsync(context, folder, session, id, fileLimit, cancellation.Token);
        }
        catch (Exception ex) when (cancellation.IsCancellationRequested && (ex is OperationCanceledException or IOException))
        {
            return revoked.IsCancellationRequested
                ? Error(StatusCodes.Status401Unauthorized, SessionExpired)
                : Failed(StatusCodes.Status499ClientClosedRequest, chunk
                    ? "傳送已中斷，請於 30 分鐘內從原本手機頁面續傳。" : "傳送已中斷，未完成的檔案可從手機重試。");
        }
        catch (BadHttpRequestException ex) when (ex.StatusCode == StatusCodes.Status413PayloadTooLarge)
        {
            return Failed(StatusCodes.Status413PayloadTooLarge, chunk ? "單一區塊不可超過 4 MiB。" : native ? NativeFileTooLarge : FileTooLarge);
        }
        catch (Exception ex) when (ex is InvalidDataException or BadHttpRequestException or FormatException)
        {
            return Failed(StatusCodes.Status400BadRequest, InvalidUpload);
        }
        catch (UnauthorizedAccessException)
        {
            return Failed(StatusCodes.Status403Forbidden, "無法寫入收件資料夾，請在電腦上選擇有寫入權限的位置。");
        }
        catch (IOException ex) when ((ex.HResult & 0xFFFF) is 39 or 112)
        {
            return Failed(StatusCodes.Status507InsufficientStorage, "電腦的儲存空間不足，請騰出空間後重試。");
        }
        catch (IOException)
        {
            return Failed(StatusCodes.Status500InternalServerError, "接收失敗，請檢查網路連線及電腦的收件資料夾。");
        }
        finally
        {
            session.Release(id);
            lock (_gate)
            {
                _activeUploads--;
                TrackTransfer(session, started: false);
                ActiveUploadsChanged?.Invoke(_activeUploads);
            }
        }
    }

    private async Task<IResult> ReceiveFileAsync(HttpContext context, string folder, Session session, string id, long fileLimit, CancellationToken cancellation)
    {
        var request = context.Request;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
            !type.MediaType.Equals("multipart/form-data", StringComparison.OrdinalIgnoreCase))
            return Error(StatusCodes.Status415UnsupportedMediaType, "請使用檔案上傳表單。");

        var boundary = HeaderUtilities.RemoveQuotes(type.Boundary).Value;
        if (string.IsNullOrWhiteSpace(boundary) || boundary.Length > 128) return Failed(400, InvalidUpload);

        // Older mobile pages do not send X-File-Size. Always enforce the limit on actual bytes.
        long? expected = null;
        if (request.Headers.TryGetValue("X-File-Size", out var sizeHeader))
        {
            if (!long.TryParse(sizeHeader.ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var size))
                return Failed(400, InvalidUpload);
            expected = size;
        }
        var oversize = fileLimit == MaxFileBytes ? FileTooLarge : NativeFileTooLarge;
        if (fileLimit > MaxFileBytes && (expected == null || id.Length != 32))
            return Failed(400, InvalidUpload);
        if (expected > fileLimit || request.ContentLength > fileLimit + MultipartOverhead)
            return Failed(StatusCodes.Status413PayloadTooLarge, oversize);

        // The first body read can be interrupted by Pause before we even see the multipart name.
        if (request.Headers.ContainsKey("X-Batch-Count")) StartBatchFile(session);
        var reader = new MultipartReader(boundary, request.Body);
        var section = await reader.ReadNextSectionAsync(cancellation);
        if (section is null || section.AsFileSection() is not { Name: "file" } file) return Failed(400, InvalidUpload);
        var safeName = SanitizeFileName(file.FileName);
        var progress = ReadBatchProgress(request.Headers, safeName, expected);
        UploadProgress?.Invoke(progress);
        long nextUpdate = Environment.TickCount64 + 150;

        // Write once, in the chosen folder, so the final rename never copies across volumes.
        var temporaryPath = Path.Combine(folder, $".iphone-bridge-{Guid.NewGuid():N}.part");
        var pending = false;
        try
        {
            long received = 0;
            await using (var output = new FileStream(temporaryPath, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                                                    65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                pending = true;
                var buffer = new byte[65536];
                int count;
                while ((count = await section.Body.ReadAsync(buffer.AsMemory(), cancellation)) != 0)
                {
                    received += count;
                    if (received > fileLimit) return Failed(StatusCodes.Status413PayloadTooLarge, oversize);
                    if (received > expected) return Failed(400, InvalidUpload);
                    await output.WriteAsync(buffer.AsMemory(0, count), cancellation);
                    if (Environment.TickCount64 >= nextUpdate)
                    {
                        UploadProgress?.Invoke(progress with { Received = progress.Received + received });
                        nextUpdate = Environment.TickCount64 + 150;
                    }
                }
                if ((expected.HasValue && expected.Value != received) || await reader.ReadNextSectionAsync(cancellation) is not null)
                    return Failed(400, InvalidUpload);
                await output.FlushAsync(cancellation);
            }

            cancellation.ThrowIfCancellationRequested();
            var receivedAt = DateTime.Now;
            var path = SaveToInbox(temporaryPath, folder, safeName, receivedAt, cancellation);
            pending = false;
            var savedName = Path.GetFileName(path);
            session.Remember(id, path, received);
            CompleteBatchFile(session, request.Headers, progress);
            UploadProgress?.Invoke(progress with
            {
                Name = savedName,
                Received = progress.Received + received,
                Total = progress.Total ?? received,
                Saved = true,
            });
            FileReceived?.Invoke(new ReceivedFile(savedName, FormatSize(received), receivedAt, FilePath: path));
            return Results.Ok(new { name = savedName, size = received });
        }
        finally
        {
            if (pending)
            {
                try { File.Delete(temporaryPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    ReportCleanupFailure();
                }
            }
        }
    }

    private static TransferProgress ReadBatchProgress(IHeaderDictionary headers, string name, long? expected)
    {
        // These values are hints for the desktop UI only. File validation always uses the stream.
        if (expected is long size &&
            int.TryParse(headers["X-Batch-Count"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var count) &&
            count is >= 1 and <= 100_000 &&
            int.TryParse(headers["X-Batch-Index"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var index) &&
            index >= 1 && index <= count &&
            long.TryParse(headers["X-Batch-Bytes"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var total) &&
            long.TryParse(headers["X-Batch-Sent"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var sent) &&
            sent <= (index - 1) * MaxResumeBytes && total >= sent + size &&
            total - sent - size <= (count - index) * MaxResumeBytes)
        {
            return new TransferProgress(name, sent, total, index, count, false);
        }
        return new TransferProgress(name, 0, expected, 1, 1, false);
    }

    private IResult Failed(int status, string message)
    {
        TransferFailed?.Invoke(message);
        return Error(status, message);
    }

    private static IResult Error(int status, string message) => Results.Json(new { error = message }, statusCode: status);

    private static string SanitizeFileName(string value)
    {
        var leaf = Path.GetFileName(value.Replace('\\', '/'));
        var invalid = Path.GetInvalidFileNameChars();
        var name = new string(leaf.Select(c => char.IsControl(c) || invalid.Contains(c) ||
            c is >= '\u202A' and <= '\u202E' or >= '\u2066' and <= '\u2069' ? '_' : c).ToArray()).Trim().TrimEnd('.', ' ');
        if (name.Length == 0) return "received-file";

        // Leave room for a collision suffix within Windows' 255 UTF-16 code unit limit.
        if (name.Length > 240)
        {
            var extension = Path.GetExtension(name);
            if (extension.Length > 80) extension = "";
            var end = 240 - extension.Length;
            if (char.IsHighSurrogate(name[end - 1])) end--;
            name = name[..end].TrimEnd('.', ' ') + extension;
            if (name.Length == 0) return "received-file";
        }

        // Windows reserves device names even with an extension, e.g. CON.jpg or COM1.txt.
        var device = name.Split('.', 2)[0].TrimEnd().ToUpperInvariant();
        if (device is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            (device.Length == 4 && (device[..3] is "COM" or "LPT") && "0123456789¹²³".Contains(device[3])))
            name = "_" + name;

        return name;
    }

    private static string MoveWithoutOverwrite(string source, string directory, string name, CancellationToken cancellation)
    {
        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);
        for (var number = 1; ; number++)
        {
            cancellation.ThrowIfCancellationRequested();
            var candidate = number == 1 ? name : $"{stem} ({number}){extension}";
            var target = Path.Combine(directory, candidate);
            try
            {
                File.Move(source, target, overwrite: false);
                return target;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && Path.Exists(target))
            {
                // The destination may have been created by another upload at the same time.
            }
        }
    }

    private static byte[] ReadIcon()
    {
        using var stream = typeof(LocalTransferServer).Assembly.GetManifestResourceStream("IPhoneBridge.Windows.wwwroot.icon.png")
            ?? throw new InvalidOperationException("找不到內嵌的應用程式圖示。");
        using var data = new MemoryStream();
        stream.CopyTo(data);
        return data.ToArray();
    }

    private static string ReadMobilePage()
    {
        var assembly = typeof(LocalTransferServer).Assembly;
        using var stream = assembly.GetManifestResourceStream("IPhoneBridge.Windows.wwwroot.index.html")
            ?? throw new InvalidOperationException("找不到內嵌的手機網頁。");
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    private static int FindAvailablePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static string FormatSize(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024d:0.#} KiB";
        if (bytes < 1024L * 1024 * 1024) return $"{bytes / 1024d / 1024d:0.0} MiB";
        return $"{bytes / 1024d / 1024d / 1024d:0.00} GiB";
    }

    private sealed record AttemptWindow(DateTimeOffset Expires, int Count);
    private sealed record ConnectRequest(string? Code);
}
