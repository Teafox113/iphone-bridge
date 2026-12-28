using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace IPhoneBridge.Windows;

public sealed record DeviceInfo(string Id, string Name, DateTime LastSeen, int Received, bool Busy);
public sealed record BridgeMessage(string Text, bool FromPc, DateTime Time);

public sealed partial class LocalTransferServer
{
    private sealed record MessageRequest(string? Text);
    private int _deviceNumber;
    private int _inFlightWrites;
    private bool _stopping;
    private bool _batchCompleted;
    private long _lastActivity;
    private volatile string _autoStop = "manual";

    public LocalTransferServer()
    {
        Shares = new SharedFileStore(_gate)
        {
            AcceptAddition = () =>
            {
                if (_stopping) return false;
                MarkActivity();
                return true;
            }
        };
    }

    public event Action? MessagesChanged;
    public event Action<TransferProgress>? DownloadProgress
    {
        add => Shares.DownloadProgress += value;
        remove => Shares.DownloadProgress -= value;
    }

    public string AutoStop
    {
        get => _autoStop;
        set => _autoStop = value is "idle10" or "idle30" or "batch" ? value : "manual";
    }

    // Session metadata, messages and batch state are protected by _gate. Temporary files have
    // their own lock so a slow file operation does not block device or message snapshots.
    private sealed partial class Session
    {
        public string Id { get; } = Guid.NewGuid().ToString("N");
        public string Name { get; }
        public DateTime LastSeen = DateTime.Now;
        public int Received;
        public int ActiveTransfers;
        public long? BatchLastActive;
        public readonly Queue<BridgeMessage> Messages = new();
    }

    private static string DeviceName(string userAgent, int number)
    {
        bool Has(string text) => userAgent.Contains(text, StringComparison.OrdinalIgnoreCase);
        var platform = Has("iPhone") ? "iPhone" :
                       Has("iPad") || (Has("Macintosh") && Has("Mobile")) ? "iPad" :
                       Has("Android") ? "Android" : Has("Windows") ? "Windows" :
                       Has("Macintosh") ? "Mac" : "行動裝置";
        return $"{platform} #{number}";
    }

    public IReadOnlyList<DeviceInfo> Devices()
    {
        lock (_gate)
        {
            return _sessions.Values.Select(s => new DeviceInfo(s.Id, s.Name, s.LastSeen,
                s.Received, s.ActiveTransfers > 0)).ToArray();
        }
    }

    public bool RevokeDevice(string id)
    {
        Session? session;
        lock (_gate)
        {
            var match = _sessions.FirstOrDefault(pair => pair.Value.Id == id);
            if (match.Key is null || !_sessions.Remove(match.Key, out session)) return false;
            ConnectedDevicesChanged?.Invoke(_sessions.Count);
        }
        session.Revoke();
        MessagesChanged?.Invoke();
        return true;
    }

    public IReadOnlyList<BridgeMessage> Messages(string id)
    {
        lock (_gate)
            return _sessions.Values.FirstOrDefault(s => s.Id == id)?.Messages.ToArray() ?? [];
    }

    public bool SendText(string id, string text)
    {
        if (!ValidText(text)) return false;
        lock (_gate)
        {
            if (_stopping) return false;
            var session = _sessions.Values.FirstOrDefault(s => s.Id == id);
            if (session is null) return false;
            AddText(session, text, fromPc: true);
        }
        MessagesChanged?.Invoke();
        return true;
    }

    private static bool ValidText(string? text) =>
        text is { Length: <= 2000 } && !string.IsNullOrWhiteSpace(text) && !text.Contains('\0');

    private void AddText(Session session, string text, bool fromPc)
    {
        if (session.Messages.Count == 30) session.Messages.Dequeue();
        session.Messages.Enqueue(new BridgeMessage(text, fromPc, DateTime.Now));
        MarkActivity();
    }

    private IResult MessageSnapshot(Session session) => Results.Ok(new
    {
        device = session.Name,
        autoStop = AutoStop,
        messages = session.Messages.ToArray()
    });

    private IResult ReadMessages(HttpContext context)
    {
        lock (_gate)
            return GetSession(context) is { } session ? MessageSnapshot(session) : Error(401, SessionExpired);
    }

    private async Task<IResult> PostMessageAsync(HttpContext context)
    {
        var session = GetSession(context);
        if (session is null) return Error(401, SessionExpired);
        if (!context.Request.HasJsonContentType()) return Error(415, "請傳送純文字訊息。");
        // 2,000 UTF-16 code units can occupy 12,000 bytes when escaped in JSON.
        var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
        if (limit is { IsReadOnly: false }) limit.MaxRequestBodySize = 16 * 1024;
        MessageRequest? request;
        try { request = await context.Request.ReadFromJsonAsync<MessageRequest>(context.RequestAborted); }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
        {
            return Error(400, "無法讀取文字訊息。");
        }
        if (!ValidText(request?.Text)) return Error(400, "訊息不可空白，最多可輸入 2,000 字。");
        IResult response;
        lock (_gate)
        {
            if (GetSession(context) != session) return Error(401, SessionExpired);
            AddText(session, request!.Text!, fromPc: false);
            response = MessageSnapshot(session);
        }
        MessagesChanged?.Invoke();
        return response;
    }

    private void MarkActivity() => Interlocked.Exchange(ref _lastActivity, Environment.TickCount64);

    private void TrackTransfer(Session session, bool started)
    {
        session.ActiveTransfers += started ? 1 : -1;
        session.LastSeen = DateTime.Now;
        MarkActivity();
    }

    private void TrackDownload(CancellationToken revoked, bool started)
    {
        lock (_gate)
        {
            var session = _sessions.Values.FirstOrDefault(s => s.Revoked == revoked);
            if (session is not null) TrackTransfer(session, started);
        }
    }

    private void StartBatchFile(Session session)
    {
        // A quick capture also signals a queue waiting behind the camera item.
        lock (_gate) session.BatchLastActive = Environment.TickCount64;
    }

    private void CompleteBatchFile(Session session, IHeaderDictionary headers, TransferProgress progress)
    {
        lock (_gate)
        {
            session.Received++;
            MarkActivity();
            if (headers["X-Quick-Capture"] == "1") return;
            if (progress.Index == progress.Count)
            {
                session.BatchLastActive = null;
                _batchCompleted = true;
            }
            else session.BatchLastActive = Environment.TickCount64;
        }
    }

    private IResult AbandonBatch(HttpContext context)
    {
        lock (_gate)
        {
            if (GetSession(context) is not { } session) return Error(401, SessionExpired);
            session.BatchLastActive = null;
            MarkActivity();
            return Results.NoContent();
        }
    }

    public bool CanAutoStop(bool afterBatch, TimeSpan idle) =>
        TimeUntilStop(afterBatch, idle) == TimeSpan.Zero;

    // Keep IsRunning true until StopAsync takes ownership of the host. Admission and this
    // decision use the same lock, including the gap before a download has read its form.
    public bool TryBeginAutoStop(bool afterBatch, TimeSpan idle)
    {
        lock (_gate)
        {
            if (TimeUntilStop(afterBatch, idle) != TimeSpan.Zero) return false;
            _stopping = true;
            return true;
        }
    }

    public TimeSpan? TimeUntilStop(bool afterBatch, TimeSpan idle)
    {
        lock (_gate)
        {
            if (!IsRunning || _stopping || _inFlightWrites > 0 ||
                _activeUploads > 0 || Shares.ActiveDownloads > 0 || PendingTransfers > 0 ||
                (afterBatch ? !_batchCompleted : idle <= TimeSpan.Zero)) return null;

            long now = Environment.TickCount64;
            foreach (var session in _sessions.Values)
            {
                if (session.BatchLastActive is not long last) continue;
                if (now - last < IdleMilliseconds) return null;
                session.BatchLastActive = null;
            }
            var limit = afterBatch ? TimeSpan.FromSeconds(15) : idle;
            var elapsed = TimeSpan.FromMilliseconds(Math.Max(0, now - Interlocked.Read(ref _lastActivity)));
            return elapsed < limit ? limit - elapsed : TimeSpan.Zero;
        }
    }
}
