using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Text.Json;
using IPhoneBridge.Windows;
using System.Security.Cryptography;
using static FeatureChecks;

var server = new LocalTransferServer();
var root = Directory.CreateTempSubdirectory("BridgeChecks-").FullName;
var inbox = Path.Combine(root, "in");
var pairingCode = RandomNumberGenerator.GetInt32(100000000).ToString("D8");
var saved = new List<ReceivedFile>();
TransferProgress? last = null;
server.FileReceived += f => saved.Add(f);
server.UploadProgress += p => last = p;
static async Task<JsonElement> Json(HttpResponseMessage response)
{
    if (!response.IsSuccessStatusCode) throw new Exception(response.StatusCode + " " + await response.Content.ReadAsStringAsync());
    return (await response.Content.ReadFromJsonAsync<JsonElement>());
}
static byte[] Hash(string path)
{
    using var stream = File.OpenRead(path);
    return SHA256.HashData(stream);
}
try
{
    var address = (await server.StartAsync(inbox, pairingCode, [IPAddress.Loopback], "clean")).Single();
    using var http = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
    http.DefaultRequestHeaders.Add("Origin", address.TrimEnd('/'));
    var page = await http.GetStringAsync("/");
    Check(page.Contains("iPhone Bridge"), "Kestrel starts and serves the embedded page");
    Check(page.Contains("capture=\"environment\"") && page.Contains("/api/resume") && page.Contains("/api/download"), "Embedded mobile UI contains capture, resume and download");
    Check(page.Contains("/api/messages") && page.Contains("id=\"speed\"") && page.Contains("/api/batch"),
        "Embedded mobile UI includes conversations, rate estimates and batch controls");
    Check((await http.GetAsync("/api/shares")).StatusCode == HttpStatusCode.Unauthorized, "Pairing required before listing files");
    var auth = await Json(await http.PostAsJsonAsync("/api/connect", new {code = pairingCode}));
    var token = auth.GetProperty("token").GetString()!;
    http.DefaultRequestHeaders.Add("X-Session-Key", token);
    var transfer = Guid.NewGuid().ToString("N");
    void UseTransfer(string value)
    {
        http.DefaultRequestHeaders.Remove("X-Transfer-Id");
        http.DefaultRequestHeaders.Add("X-Transfer-Id", value);
    }
    UseTransfer(transfer);
    const int chunk = 4 * 1024 * 1024;
    var video = RandomNumberGenerator.GetBytes(chunk * 2 + 18251);
    var meta = new {name = "影片測試.mp4", size = video.LongLength, lastModified = 12345L};
    async Task<JsonElement> Resume() => await Json(await http.PostAsJsonAsync("/api/resume", meta));
    async Task<HttpResponseMessage> PostChunk(int offset, int length)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/chunk");
        req.Headers.Add("X-File-Offset", offset.ToString());
        req.Headers.Add("X-Batch-Bytes", video.Length.ToString());
        req.Headers.Add("X-Batch-Sent", "0");
        req.Headers.Add("X-Batch-Index", "1");
        req.Headers.Add("X-Batch-Count", "1");
        req.Content = new ByteArrayContent(video, offset, length);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        return await http.SendAsync(req);
    }
    var start = await Resume();
    Check(start.GetProperty("chunkSize").GetInt32() == chunk && start.GetProperty("offset").GetInt64() == 0, "Large transfer starts at zero");
    var first = await Json(await PostChunk(0, chunk));
    Check(first.GetProperty("offset").GetInt32() == chunk && server.PendingTransfers == 1, "First 4 MiB retained");
    Check((await PostChunk(0, chunk)).StatusCode == HttpStatusCode.Conflict, "Wrong offset rejected");
    Check((await PostChunk(chunk, 1024)).StatusCode == HttpStatusCode.BadRequest, "Truncated block rejected");
    using (var req = new HttpRequestMessage(HttpMethod.Post, "/api/chunk"))
    {
        req.Headers.Add("X-File-Offset", chunk.ToString());
        req.Headers.TransferEncodingChunked = true;
        req.Content = new ByteArrayContent(video, chunk, 320001);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        Check((await http.SendAsync(req)).StatusCode == HttpStatusCode.BadRequest, "Incomplete stream rolled back");
    }
    Check(!File.Exists(Path.Combine(inbox, meta.name)) && saved.Count == 0, "Partial file not promoted");
    var resumed = await Resume();
    Check(resumed.GetProperty("offset").GetInt64() == chunk, "Retry returns confirmed bytes only");
    await Json(await PostChunk(chunk, chunk));
    await Json(await PostChunk(chunk * 2, video.Length - chunk * 2));
    Check(Hash(Path.Combine(inbox,meta.name)).SequenceEqual(SHA256.HashData(video)) && saved.Count == 1, "Resumed video matches every byte");
    Check(last is { Saved:true } && last.Received == video.Length && last.Total == video.Length, "Confirmed final progress");
    Check((await Resume()).GetProperty("complete").GetBoolean() && saved.Count == 1, "Lost receipt does not duplicate video");
    if (args.Contains("--large"))
    {
        // Use the first block again and again, changing the block number. Memory stays bounded.
        long length = (2L << 30) + 100;
        var large = new {name="large.mp4",size=length,lastModified=12345678L};
        UseTransfer(Guid.NewGuid().ToString("N"));
        await Json(await http.PostAsJsonAsync("/api/resume", large));
        using var expected = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (long offset = 0; offset < length; offset += chunk)
        {
            if (offset == 2L << 30)
            {
                var progress = await Json(await http.PostAsJsonAsync("/api/resume", large));
                Check(progress.GetProperty("offset").GetInt64() == offset, "Resume across the signed 32-bit boundary");
            }
            var bytes = (int)Math.Min(length - offset, chunk);
            BitConverter.TryWriteBytes(video.AsSpan(0, 8), offset);
            expected.AppendData(video, 0, bytes);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/chunk");
            request.Headers.Add("X-File-Offset", offset.ToString());
            request.Content = new ByteArrayContent(video, 0, bytes);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using var response = await http.SendAsync(request);
            var result = await Json(response);
            if (result.GetProperty("offset").GetInt64() != offset + bytes) throw new Exception("Lost a block");
        }
        var path = Path.Combine(inbox, large.name);
        Check(Hash(path).SequenceEqual(expected.GetHashAndReset()), "Resumed 2 GiB + 100 bytes confirmed by SHA-256");
        File.Delete(path);
    }
    UseTransfer(Guid.NewGuid().ToString("N"));
    var big = await Json(await http.PostAsJsonAsync("/api/resume", new {name = "size.mp4", size = 64L << 30, lastModified = 1L}));
    Check(big.GetProperty("offset").GetInt64() == 0, "64 GiB metadata accepted");
    Check((await http.DeleteAsync("/api/resume")).IsSuccessStatusCode && server.PendingTransfers == 0, "Cancellation cleans partial files");
    Check((await http.PostAsJsonAsync("/api/resume", new {name="size.mp4",size=(64L << 30)+1,lastModified=0})).StatusCode == HttpStatusCode.RequestEntityTooLarge, "Above limit rejected");
    var photo = new byte[]{255,216,255,224,48,47,61,32,49,255,217};
    var name = "拍照測試.jpg";
    File.WriteAllText(Path.Combine(inbox, name), "keep");
    using var form = new MultipartFormDataContent();
    var content = new ByteArrayContent(photo);
    content.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
    form.Add(content, "file", name);
    http.DefaultRequestHeaders.Add("X-File-Size",photo.Length.ToString());
    var shot = await Json(await http.PostAsync("/api/upload", form));
    Check(shot.GetProperty("name").GetString() == "拍照測試 (2).jpg" && File.ReadAllBytes(saved.Last().FilePath!).SequenceEqual(photo), "JPEG multipart and duplicate naming");
    Check(File.ReadAllText(Path.Combine(inbox, name)) == "keep", "Existing photo untouched");
    var local = Path.Combine(root, "分享影片.mov");
    await File.WriteAllBytesAsync(local,video);
    var selection = server.Shares.Add(local);
    var listing = await Json(await http.GetAsync("/api/shares"));
    var files = listing.GetProperty("files");
    Check(files.GetArrayLength() == 1 && files[0].EnumerateObject().Count() == 3 &&
        files[0].GetProperty("name").GetString() == selection.Name &&
        files[0].GetProperty("size").GetInt64() == selection.Size &&
        files[0].GetProperty("id").GetString() == selection.Id, "Only explicitly shared file metadata listed");
    async Task<HttpResponseMessage> Download(string key)
    {
        using var form = new FormUrlEncodedContent(new Dictionary<string,string> {["id"]=selection.Id,["sessionKey"]=key});
        return await http.PostAsync("/api/download",form);
    }
    Check((await Download("")).StatusCode == HttpStatusCode.Unauthorized, "Missing download session rejected");
    http.DefaultRequestHeaders.Remove("X-Session-Key");
    var streamed = new TaskCompletionSource<TransferProgress>(TaskCreationOptions.RunContinuationsAsynchronously);
    server.DownloadProgress += progress => { if (progress.Saved) streamed.TrySetResult(progress); };
    using var download = await Download(token);
    Check(download.IsSuccessStatusCode && download.Content.Headers.ContentDisposition?.FileNameStar == selection.Name && (await download.Content.ReadAsByteArrayAsync()).SequenceEqual(video), "POST download streams original bytes and Unicode name");
    var finalDownload = await streamed.Task.WaitAsync(TimeSpan.FromSeconds(5));
    Check(finalDownload.Name == selection.Name && finalDownload.Total == video.Length &&
        finalDownload.Received == video.Length, "Download progress reaches the expected file length");
    server.Shares.Remove(selection.Id);
    Check((await Download(token)).StatusCode == HttpStatusCode.NotFound && File.Exists(local), "Revoked share retains source file");
    http.DefaultRequestHeaders.Add("X-Session-Key", token);
    UseTransfer(Guid.NewGuid().ToString("N"));
    await Resume();
    Check((await http.PostAsync("/api/disconnect", null)).IsSuccessStatusCode && server.PendingTransfers == 0, "Disconnect cleans paused uploads");
    Check((await http.GetAsync("/api/shares")).StatusCode == HttpStatusCode.Unauthorized, "Disconnected session cannot access shares");
    server.Shares.Add(local);
    await server.StopAsync();
    Check(!server.IsRunning && server.Shares.Snapshot().Count == 0 && !Directory.EnumerateFiles(inbox, "*.part").Any(), "Stop clears all shares and staging files");
    await FeatureChecks.Run(root);
    await NativeChecks.Run(root);
    await DeviceChecks.Run(root);
}
finally
{
    await server.StopAsync();
    // Remove only this run's synthetic files from its newly created scratch directory.
    if (Directory.Exists(inbox))
    {
        foreach (var file in Directory.EnumerateFiles(inbox)) File.Delete(file);
        Directory.Delete(inbox);
    }
    File.Delete(Path.Combine(root, "分享影片.mov"));
    Directory.Delete(root);
}
