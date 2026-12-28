using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using IPhoneBridge.Windows;
using static FeatureChecks;

internal static class DeviceChecks
{
    internal static async Task Run(string root)
    {
        var server = new LocalTransferServer { AutoStop = "batch" };
        var inbox = Path.Combine(root, "devices");
        var code = RandomNumberGenerator.GetInt32(100000000).ToString("D8");
        var idle = TimeSpan.FromMinutes(10);
        try
        {
            var address = (await server.StartAsync(inbox, code, [IPAddress.Loopback], "clean")).Single();
            using var a = await Pair(address, code, "iPhone");
            using var b = await Pair(address, code, "Android");
            var devices = server.Devices();
            var iphone = devices.Single(d => d.Name.StartsWith("iPhone"));
            var android = devices.Single(d => d.Name.StartsWith("Android"));
            Check(devices.Count == 2 && iphone.Id != android.Id, "Two independent paired devices");
            using var stranger = new HttpClient(new SocketsHttpHandler { UseProxy = false }) { BaseAddress = new Uri(address) };
            Check((await stranger.GetAsync("/api/messages")).StatusCode == HttpStatusCode.Unauthorized,
                "Pairing required to read messages");
            const string literal = "測試 <b>文字</b>\nhttps://example.org/";
            using var post = await a.PostAsJsonAsync("/api/messages", new { text = literal });
            post.EnsureSuccessStatusCode();
            Check(server.Messages(iphone.Id).Single() is { Text: literal, FromPc: false } &&
                server.Messages(android.Id).Count == 0, "Phone text preserved verbatim and isolated");
            Check(server.SendText(iphone.Id, "回覆") && !server.SendText(iphone.Id, "   ") &&
                (await b.PostAsJsonAsync("/api/messages", new { text = new string('a', 2001) })).StatusCode == HttpStatusCode.BadRequest,
                "Desktop reply and message limits");
            var reply = await a.GetFromJsonAsync<JsonElement>("/api/messages");
            var other = await b.GetFromJsonAsync<JsonElement>("/api/messages");
            Check(reply.GetProperty("messages")[1].GetProperty("fromPc").GetBoolean() &&
                reply.GetProperty("messages")[1].GetProperty("text").GetString() == "回覆" &&
                other.GetProperty("messages").GetArrayLength() == 0 &&
                other.GetProperty("autoStop").GetString() == "batch", "Replies target only the selected phone");
            for (int i = 0; i < 35; i++) server.SendText(android.Id, i.ToString());
            Check(server.Messages(android.Id).Count == 30 && server.Messages(android.Id)[0].Text == "5", "Bounded in-memory chat");
            await Upload(a, "quick.jpg", capture: true);
            Check(server.TimeUntilStop(true, idle) == null, "A quick capture with a retained queue is not a finished batch");
            await Task.WhenAll(Upload(a, "a.jpg", 1, 2), Upload(b, "b.jpg"));
            Check(server.Devices().Single(d => d.Id == iphone.Id).Received == 2 &&
                server.Devices().Single(d => d.Id == android.Id).Received == 1 &&
                server.TimeUntilStop(true, idle) == null && server.TimeUntilStop(false, idle) == null,
                "One phone's incomplete batch protects both devices from auto-stop");
            using var abandon = await a.DeleteAsync("/api/batch");
            abandon.EnsureSuccessStatusCode();
            a.DefaultRequestHeaders.Add("X-Transfer-Id", Guid.NewGuid().ToString("N"));
            using var resume = await a.PostAsJsonAsync("/api/resume", new { name = "pending.mp4", size = 8L << 20, lastModified = 1L });
            resume.EnsureSuccessStatusCode();
            Check(server.PendingTransfers == 1 && server.TimeUntilStop(true, idle) == null &&
                server.TimeUntilStop(false, idle) == null, "Paused large uploads prevent early shutdown");
            Check(server.RevokeDevice(iphone.Id) && !server.SendText(iphone.Id, "x") &&
                server.Messages(iphone.Id).Count == 0 && server.PendingTransfers == 0 &&
                (await a.GetAsync("/api/messages")).StatusCode == HttpStatusCode.Unauthorized &&
                (await b.GetAsync("/api/status")).IsSuccessStatusCode && server.Devices().Count == 1,
                "Revoking one phone clears its partial files and messages without losing the other");
            await Upload(b, "last.jpg");
            await Task.Delay(100);
            Check(server.TimeUntilStop(true, idle) > TimeSpan.Zero && !server.TryBeginAutoStop(true, idle),
                "Batch grace period is enforced");
            await Task.Delay(TimeSpan.FromMilliseconds(15100));
            using var poll = await b.GetAsync("/api/messages");
            Check(poll.IsSuccessStatusCode && server.CanAutoStop(false, TimeSpan.FromSeconds(1)) &&
                server.TryBeginAutoStop(true, idle) && !server.TryBeginAutoStop(true, idle),
                "Read-only heartbeats do not reset idle or batch countdowns");
            Check((await b.PostAsJsonAsync("/api/messages", new { text = "late" })).StatusCode == HttpStatusCode.ServiceUnavailable,
                "Stop decision closes admission before shutdown");
            await server.StopAsync();
            Check(server.Devices().Count == 0 && server.Messages(android.Id).Count == 0 &&
                File.Exists(Path.Combine(inbox, "last.jpg")), "Shutdown removes conversations but preserves received files");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(inbox)) Directory.Delete(inbox, recursive: true);
        }
    }
}
