using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace IPhoneBridge.Windows;

public sealed partial class LocalTransferServer
{
    private const int ChunkSize = 4 * 1024 * 1024;
    private const long MaxResumeBytes = 64L * 1024 * 1024 * 1024;
    private const int MaxPartsPerSession = 4;
    private const int MaxParts = 16;
    private const long IdleMilliseconds = 30 * 60 * 1000;
    private int _partialCount;
    private System.Threading.Timer? _partialSweep;
    public int PendingTransfers => Volatile.Read(ref _partialCount);
    public event Action? PendingTransfersChanged;

    private sealed record ResumeRequest(string? Name, long Size, long LastModified);

    private void SweepExpired(object? state)
    {
        Session[] sessions;
        lock (_gate) sessions = _sessions.Values.ToArray();
        foreach (var session in sessions) session.CleanupParts(revoke: false);
    }

    // Hold an exclusive handle between chunks. No client-supplied value ever names the partial file.
    private sealed class PartialFile(string folder, ResumeRequest info)
    {
        public readonly ResumeRequest Info = info;
        public readonly string SafeName = SanitizeFileName(info.Name!);
        public readonly string Path = System.IO.Path.Combine(folder, $".iphone-bridge-{Guid.NewGuid():N}.part");
        public readonly CancellationTokenSource Discard = new();
        public FileStream Output = null!;
        public long Offset;
        public long LastUsed = Environment.TickCount64;
        public long NextProgress;

        public void Open(FileMode mode) =>
            Output = new FileStream(Path, mode, FileAccess.Write, FileShare.None, 1,
                                    FileOptions.Asynchronous | FileOptions.SequentialScan);
    }

    private sealed partial class Session
    {
        private readonly LocalTransferServer _owner;
        private readonly Dictionary<string, PartialFile> _parts = new(StringComparer.Ordinal);

        // _pending serializes requests for one ID, including multipart retries and receipt queries.
        public IResult BeginOrResume(string id, string folder, ResumeRequest info)
        {
            lock (_pending)
            {
                if (Revoked.IsCancellationRequested) return Error(401, SessionExpired);
                if (_parts.TryGetValue(id, out var part))
                {
                    if (part.Info != info) return Error(409, "檔案資料已改變，請移除後重新選取。");
                    if (Environment.TickCount64 - part.LastUsed < IdleMilliseconds)
                        return Results.Ok(new { offset = part.Offset, chunkSize = ChunkSize });
                    RemovePart(id);
                }
                if (_parts.Count >= MaxPartsPerSession || !_owner.ReserveSlot())
                    return Error(429, "待續傳檔案已滿，請先完成或移除其他待傳項目。");
                try
                {
                    part = new PartialFile(folder, info);
                    part.Open(FileMode.CreateNew);
                    _parts.Add(id, part);
                    _owner.NotifyPendingTransfersChanged();
                    return Results.Ok(new { offset = 0L, chunkSize = ChunkSize });
                }
                catch
                {
                    Interlocked.Decrement(ref _owner._partialCount);
                    throw;
                }
            }
        }

        public PartialFile? GetPart(string id)
        {
            lock (_pending)
            {
                if (!_parts.TryGetValue(id, out var part)) return null;
                if (Environment.TickCount64 - part.LastUsed < IdleMilliseconds) return part;
                RemovePart(id);
                return null;
            }
        }

        public IResult CancelPart(string id)
        {
            lock (_pending)
            {
                if (_parts.TryGetValue(id, out var part))
                {
                    if (_pending.Contains(id)) part.Discard.Cancel();
                    else RemovePart(id);
                }
                else if (_pending.Contains(id)) return Error(409, "請稍後再移除此檔案。");
                return Results.NoContent();
            }
        }

        public void CleanupParts(bool revoke)
        {
            lock (_pending)
            {
                foreach (var (id, part) in _parts.ToArray())
                {
                    if (!_pending.Contains(id) && (revoke || Environment.TickCount64 - part.LastUsed >= IdleMilliseconds))
                        RemovePart(id);
                }
            }
        }

        public void Release(string id)
        {
            lock (_pending)
            {
                _pending.Remove(id);
                if (!_parts.TryGetValue(id, out var part)) return;
                if (Revoked.IsCancellationRequested || part.Discard.IsCancellationRequested) RemovePart(id);
                else part.LastUsed = Environment.TickCount64;
            }
        }

        public void FinishPart(string id, string path, long size)
        {
            lock (_pending)
            {
                Remember(id, path, size);
                RemovePart(id, saved: true);
            }
        }

        private void RemovePart(string id, bool saved = false)
        {
            if (!_parts.Remove(id, out var part)) return;
            Interlocked.Decrement(ref _owner._partialCount);
            _owner.NotifyPendingTransfersChanged();
            part.Discard.Dispose();
            try
            {
                try { part.Output.Dispose(); }
                finally { if (!saved) File.Delete(part.Path); }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                _owner.ReportCleanupFailure();
            }
        }
    }

    private bool ReserveSlot()
    {
        if (Interlocked.Increment(ref _partialCount) <= MaxParts) return true;
        Interlocked.Decrement(ref _partialCount);
        return false;
    }

    private void ReportCleanupFailure() =>
        TransferFailed?.Invoke("無法移除未完成的 .part 暫存檔，請檢查收件資料夾的權限。");

    private void NotifyPendingTransfersChanged() => PendingTransfersChanged?.Invoke();

    private async Task<IResult> ResumeAsync(HttpContext context, string folder)
    {
        var session = GetSession(context);
        if (session is null) return Error(401, SessionExpired);
        var id = context.Request.Headers[TransferHeader].ToString();
        if (!context.Request.HasJsonContentType()) return Error(415, "請提供檔案資訊。");
        ResumeRequest? info;
        try { info = await context.Request.ReadFromJsonAsync<ResumeRequest>(context.RequestAborted); }
        catch (Exception ex) when (ex is JsonException or IOException or InvalidOperationException)
        {
            return Error(400, "無法讀取檔案資訊。");
        }

        if (info is null || string.IsNullOrWhiteSpace(info.Name) || info.Size <= 0)
            return Error(400, "請重新選取要傳送的檔案。");
        if (info.Size > MaxResumeBytes) return Error(413, "單一檔案不可超過 64 GiB。");
        if (session.CheckTransfer(id, folder, reserve: true, chunk: true) is { } response) return response;
        try
        {
            MarkActivity();
            return session.BeginOrResume(id, folder, info);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Failed(500, "無法建立暫存檔，請檢查收件資料夾的權限和剩餘空間。");
        }
        finally { session.Release(id); }
    }

    private IResult CancelResume(HttpContext context)
    {
        var session = GetSession(context);
        if (session is null) return Error(401, SessionExpired);
        var id = context.Request.Headers[TransferHeader].ToString();
        if (id.Length != 32 || !id.All(char.IsAsciiHexDigitLower)) return Error(400, "傳送識別碼格式不正確。");
        MarkActivity();
        return session.CancelPart(id);
    }

    private async Task<IResult> ReceiveChunkAsync(HttpContext context, string folder, Session session, string id, CancellationToken cancellation)
    {
        var request = context.Request;
        if (!string.Equals(request.ContentType, "application/octet-stream", StringComparison.OrdinalIgnoreCase))
            return Error(415, "請使用二進位資料傳送區塊。");
        if (!long.TryParse(request.Headers["X-File-Offset"].ToString(), NumberStyles.None, CultureInfo.InvariantCulture, out var offset))
            return Error(400, "無法讀取續傳位置。");
        var part = session.GetPart(id);
        if (part is null) return Error(409, "續傳已逾時或取消，請重新確認傳送進度。");
        if (offset != part.Offset) return Error(409, "傳送進度已更新，請重新確認續傳位置。");
        var size = part.Info.Size;
        int length = (int)Math.Min(ChunkSize, size - offset);
        if (request.ContentLength is long supplied && supplied != length) return Error(400, InvalidUpload);

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellation, part.Discard.Token);
        var token = linked.Token;
        var progress = ReadBatchProgress(request.Headers, part.SafeName, size);
        if (progress.Count > 1 || request.Headers["X-Quick-Capture"] == "1") StartBatchFile(session);
        void Report(long done)
        {
            if (Environment.TickCount64 < part.NextProgress) return;
            part.NextProgress = Environment.TickCount64 + 150;
            UploadProgress?.Invoke(progress with { Received = progress.Received + done });
        }

        Report(offset);
        var buffer = ArrayPool<byte>.Shared.Rent(65536);
        try
        {
            int written = 0;
            while (written < length)
            {
                var count = await request.Body.ReadAsync(buffer.AsMemory(0, Math.Min(buffer.Length, length - written)), token);
                if (count == 0) return Failed(400, InvalidUpload);
                await part.Output.WriteAsync(buffer.AsMemory(0, count), token);
                written += count;
                Report(offset + written);
            }
            // A chunked HTTP body may not declare its length. Verify EOF before committing any bytes.
            if (await request.Body.ReadAsync(buffer.AsMemory(0, 1), token) != 0) return Failed(400, InvalidUpload);
            await part.Output.FlushAsync(token);
            token.ThrowIfCancellationRequested();
            if (offset + length < size)
            {
                part.Offset += length;
                return Results.Ok(new { offset = part.Offset });
            }

            // Only a fully written, closed file may become visible under its final name.
            await part.Output.DisposeAsync();
            var receivedAt = DateTime.Now;
            var path = SaveToInbox(part.Path, folder, part.SafeName, receivedAt, token);
            part.Offset = size;
            var savedName = Path.GetFileName(path);
            session.FinishPart(id, path, size);
            CompleteBatchFile(session, request.Headers, progress);
            UploadProgress?.Invoke(progress with
            {
                Name = savedName,
                Received = progress.Received + size,
                Saved = true,
            });
            FileReceived?.Invoke(new ReceivedFile(savedName, FormatSize(size), receivedAt, FilePath: path));
            return Results.Ok(new { name = savedName, size, offset = size, complete = true });
        }
        catch (Exception ex) when (part.Discard.IsCancellationRequested && (ex is IOException or OperationCanceledException))
        {
            return Error(409, "已取消續傳。");
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
            if (part.Offset == offset && !session.Revoked.IsCancellationRequested && !part.Discard.IsCancellationRequested)
            {
                try
                {
                    // A failed final rename also rolls back only the current chunk, not the previous ones.
                    if (!part.Output.CanWrite) part.Open(FileMode.Open);
                    if (part.Output.Length < offset) throw new IOException();
                    part.Output.SetLength(offset);
                    part.Output.Position = offset;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    part.Discard.Cancel();
                    TransferFailed?.Invoke("無法保留續傳進度，請檢查收件資料夾後重新傳送。");
                }
            }
        }
    }
}
