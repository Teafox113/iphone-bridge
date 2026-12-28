using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;
using Microsoft.Win32.SafeHandles;

namespace IPhoneBridge.Windows;

// Only this projection crosses the network. Paths and file handles stay on the PC.
public sealed record SharedFile(string Id, string Name, long Size);

public sealed class SharedFileStore
{
    private const int MaxShares = 50;
    private const int MaxDownloads = 4;
    private const string SessionExpired = "配對已失效，請重新掃描電腦上的 QR Code。";
    private readonly object _gate;
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private int _activeDownloads;
    private int _generation;

    public event Action<int>? ActiveDownloadsChanged;
    public event Action<TransferProgress>? DownloadProgress;
    internal Func<bool>? AcceptAddition { get; init; }
    internal int ActiveDownloads => Volatile.Read(ref _activeDownloads);

    public SharedFileStore() : this(new object()) { }

    // Use the server admission lock for brief metadata updates. No file I/O, cancellation
    // callbacks or network writes take place while holding it.
    internal SharedFileStore(object gate) => _gate = gate;

    // The store owns one reference. Each download owns another until its last
    // async read finishes, including when the user stops sharing midway through.
    private sealed class Entry(string path, SafeFileHandle handle, SharedFile item, DateTime modified)
    {
        public readonly string Path = path;
        public readonly SafeFileHandle Handle = handle;
        public readonly SharedFile Item = item;
        public readonly DateTime Modified = modified;
        public readonly CancellationTokenSource Stop = new();
        private int _references = 1;

        public void Acquire() => Interlocked.Increment(ref _references);

        public void Release()
        {
            if (Interlocked.Decrement(ref _references) != 0) return;
            Handle.Dispose();
            Stop.Dispose();
        }

        public void Retire()
        {
            try { Stop.Cancel(); }
            finally { Release(); }
        }
    }

    public SharedFile Add(string path)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath)!;
            if (fullPath.StartsWith(@"\\?\", StringComparison.Ordinal) ||
                fullPath.StartsWith(@"\\.\", StringComparison.Ordinal) ||
                fullPath.AsSpan(root.Length).Contains(':'))
                throw new InvalidOperationException("請選擇一般檔案，無法分享裝置或替代資料流。");

            int generation;
            lock (_gate)
            {
                if (FindExisting(fullPath) is { } existing) return existing;
                generation = _generation;
            }

            // Pin the selected file for the lifetime of the share. A later
            // download never resolves a client-supplied path or reopens a name.
            EnsureRegularFile(fullPath);
            var handle = File.OpenHandle(fullPath, FileMode.Open, FileAccess.Read, FileShare.Read,
                FileOptions.Asynchronous | FileOptions.SequentialScan);
            try
            {
                EnsureRegularFile(fullPath);
                if ((File.GetAttributes(handle) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                    throw new InvalidOperationException("請選擇一般檔案，無法分享資料夾或連結。");

                var item = new SharedFile(Guid.NewGuid().ToString("N"), Path.GetFileName(fullPath), RandomAccess.GetLength(handle));
                var modified = File.GetLastWriteTimeUtc(handle);
                lock (_gate)
                {
                    if (generation != _generation) throw new InvalidOperationException("本次分享已結束。");
                    if (FindExisting(fullPath) is { } existing) return existing;
                    if (AcceptAddition?.Invoke() == false) throw new InvalidOperationException("接收服務正在停止。");
                    _entries.Add(item.Id, new Entry(fullPath, handle, item, modified));
                    handle = null; // Ownership transferred to the store.
                    return item;
                }
            }
            finally { handle?.Dispose(); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new InvalidOperationException("無法讀取檔案。請確認檔案仍存在、可供讀取，且沒有其他程式正在寫入。", ex);
        }
    }

    private SharedFile? FindExisting(string path)
    {
        foreach (var entry in _entries.Values)
            if (string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)) return entry.Item;
        if (_entries.Count >= MaxShares) throw new InvalidOperationException($"一次最多分享 {MaxShares} 個檔案，請先移除部分項目。");
        return null;
    }

    private static void EnsureRegularFile(string path)
    {
        if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            throw new InvalidOperationException("請選擇一般檔案，無法分享資料夾或連結。");
        for (var dir = Directory.GetParent(path); dir is not null; dir = dir.Parent)
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("無法從連結資料夾分享，請改選原始檔案。");
    }

    public IReadOnlyList<SharedFile> Snapshot()
    {
        lock (_gate) return _entries.Values.Select(entry => entry.Item).ToArray();
    }

    public void Remove(string id)
    {
        Entry? removed;
        lock (_gate) _entries.Remove(id, out removed);
        removed?.Retire();
    }

    public void Clear()
    {
        Entry[] removed;
        lock (_gate)
        {
            _generation++;
            removed = _entries.Values.ToArray();
            _entries.Clear();
        }
        foreach (var entry in removed) entry.Retire();
    }

    public void Map(WebApplication app, Func<HttpContext, CancellationToken?> getSession,
        Action<CancellationToken, bool>? trackDownload = null)
    {
        app.MapGet("/api/shares", (HttpContext context) =>
        {
            if (getSession(context) is not { IsCancellationRequested: false })
                return Results.Json(new { error = SessionExpired }, statusCode: StatusCodes.Status401Unauthorized);
            return Results.Ok(new { files = Snapshot() });
        });
        app.MapPost("/api/download", (HttpContext context) => DownloadAsync(context, getSession, trackDownload));
    }

    private async Task DownloadAsync(HttpContext context, Func<HttpContext, CancellationToken?> getSession,
        Action<CancellationToken, bool>? trackDownload)
    {
        var request = context.Request;
        if (!MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ||
            !type.MediaType.Equals("application/x-www-form-urlencoded", StringComparison.OrdinalIgnoreCase))
        {
            await ErrorAsync(context, 415, "請從傳輸頁面下載檔案。");
            return;
        }

        // Native form submission lets the browser stream directly to its
        // download manager. Keep the session key out of URLs and browser history.
        IFormCollection form;
        try { form = await request.ReadFormAsync(context.RequestAborted); }
        catch (Exception ex) when (ex is InvalidDataException or IOException or InvalidOperationException)
        {
            await ErrorAsync(context, 400, "無法讀取下載要求，請重新操作。");
            return;
        }
        var key = form["sessionKey"].ToString();
        if (key.Length != 64 || !key.All(char.IsAsciiHexDigit))
        {
            await ErrorAsync(context, 401, SessionExpired);
            return;
        }
        request.Headers["X-Session-Key"] = key;
        var session = getSession(context);
        request.Headers.Remove("X-Session-Key");
        if (session is not { IsCancellationRequested: false } revoked)
        {
            await ErrorAsync(context, 401, SessionExpired);
            return;
        }

        Entry? entry;
        lock (_gate)
        {
            _entries.TryGetValue(form["id"].ToString(), out entry);
            if (entry != null)
            {
                if (_activeDownloads >= MaxDownloads)
                {
                    context.Response.Headers.RetryAfter = "3";
                    context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                    return;
                }
                entry.Acquire();
                _activeDownloads++;
                ActiveDownloadsChanged?.Invoke(_activeDownloads);
            }
        }
        if (entry == null)
        {
            await ErrorAsync(context, 404, "電腦已停止分享這個檔案。");
            return;
        }

        try
        {
            trackDownload?.Invoke(revoked, true);
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, revoked, entry.Stop.Token);
            var cancellation = stop.Token;
            cancellation.ThrowIfCancellationRequested();
            var item = entry.Item;
            if (RandomAccess.GetLength(entry.Handle) != item.Size || File.GetLastWriteTimeUtc(entry.Handle) != entry.Modified)
            {
                await ErrorAsync(context, 409, "檔案已變更，請在電腦上重新分享。");
                return;
            }

            var disposition = new ContentDispositionHeaderValue("attachment");
            disposition.SetHttpFileName(item.Name);
            context.Response.Headers.ContentDisposition = disposition.ToString();
            context.Response.ContentType = "application/octet-stream";
            context.Response.ContentLength = item.Size;

            // Explicit offsets allow several devices to read the same pinned
            // file concurrently without sharing a mutable stream position.
            var buffer = new byte[65536];
            var progress = new TransferProgress(item.Name, 0, item.Size, 1, 1, false);
            DownloadProgress?.Invoke(progress);
            long nextUpdate = Environment.TickCount64 + 150;
            for (long offset = 0; offset < item.Size;)
            {
                var chunk = buffer.AsMemory(0, (int)Math.Min(buffer.Length, item.Size - offset));
                var read = await RandomAccess.ReadAsync(entry.Handle, chunk, offset, cancellation);
                if (read == 0) throw new EndOfStreamException();
                cancellation.ThrowIfCancellationRequested();
                await context.Response.Body.WriteAsync(chunk[..read], cancellation);
                offset += read;
                if (Environment.TickCount64 >= nextUpdate)
                {
                    DownloadProgress?.Invoke(progress with { Received = offset });
                    nextUpdate = Environment.TickCount64 + 150;
                }
            }
            await context.Response.Body.FlushAsync(cancellation);
            cancellation.ThrowIfCancellationRequested();
            DownloadProgress?.Invoke(progress with { Received = item.Size, Saved = true });
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or UnauthorizedAccessException)
        {
            // Never append an error message to a partial binary attachment.
            if (context.Response.HasStarted || context.RequestAborted.IsCancellationRequested)
                context.Abort();
            else
            {
                context.Response.Headers.Remove(HeaderNames.ContentDisposition);
                context.Response.ContentLength = null;
                await ErrorAsync(context, revoked.IsCancellationRequested ? 401 : 410,
                    revoked.IsCancellationRequested ? SessionExpired : "檔案已無法下載，請在電腦上重新分享。");
            }
        }
        finally
        {
            trackDownload?.Invoke(revoked, false);
            entry.Release();
            lock (_gate)
            {
                _activeDownloads--;
                ActiveDownloadsChanged?.Invoke(_activeDownloads);
            }
        }
    }

    private static Task ErrorAsync(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        context.Response.ContentType = "text/plain; charset=utf-8";
        return context.Response.WriteAsync(message, context.RequestAborted);
    }
}
