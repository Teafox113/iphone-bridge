using System.Net;
using System.Net.Http.Json;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IPhoneBridge.Windows;
using static FeatureChecks;

internal static class NativeChecks
{
    internal static async Task Run(string root)
    {
        var server = new LocalTransferServer();
        var inbox = Path.Combine(root, "native");
        var code = RandomNumberGenerator.GetInt32(100000000).ToString("D8");
        var received = new List<ReceivedFile>();
        server.FileReceived += f => received.Add(f);
        try
        {
            var address = (await server.StartAsync(inbox, code, [IPAddress.Loopback], "clean")).Single();
            using var phone = await Pair(address, code, "Bridge/0.5 (iPhone)");
            using var icon = await phone.GetAsync("/icon.png");
            Check(icon.Content.Headers.ContentType?.MediaType == "image/png" &&
                (await icon.Content.ReadAsByteArrayAsync()).AsSpan(1,3).SequenceEqual("PNG"u8),
                "Mobile app icon embedded as PNG");
            var token = phone.DefaultRequestHeaders.GetValues("X-Session-Key").Single();
            phone.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
            Check((await phone.GetAsync("/api/status")).StatusCode == HttpStatusCode.Unauthorized,
                "Ambiguous session credentials refused");
            phone.DefaultRequestHeaders.Remove("X-Session-Key");
            Check((await phone.GetAsync("/api/status")).IsSuccessStatusCode, "Native bearer pairing");
            string id = Guid.NewGuid().ToString("N");
            string boundary = "Bridge-" + id;
            var body = Encoding.UTF8.GetBytes("--" + boundary +
                "\r\nContent-Disposition: form-data; name=\"file\"; filename=\"原生相片.HEIC\"\r\nContent-Type: application/octet-stream\r\n\r\nsample\r\n--" +
                boundary + "--\r\n");
            async Task<HttpResponseMessage> UploadOne(long size)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "/api/upload");
                request.Headers.Add("X-Native-Upload", "1");
                request.Headers.Add("X-File-Size", size.ToString());
                request.Headers.Add("X-Transfer-Id", id);
                request.Content = new ByteArrayContent(body);
                request.Content.Headers.ContentType = MediaTypeHeaderValue.Parse("multipart/form-data; boundary=" + boundary);
                return await phone.SendAsync(request);
            }
            Check((await UploadOne((64L << 30)+1)).StatusCode == HttpStatusCode.RequestEntityTooLarge,
                "Native iOS upload over 64 GiB blocked");
            Check((await UploadOne(3L << 30)).StatusCode == HttpStatusCode.BadRequest && received.Count == 0,
                "Native oversized incomplete body never promoted");
            using var result = await UploadOne(6);
            result.EnsureSuccessStatusCode();
            Check(received.Count == 1 && received[0].Name == "原生相片.HEIC" &&
                File.ReadAllText(received[0].FilePath!) == "sample", "Native iOS multipart body saved exactly");
            phone.DefaultRequestHeaders.Add("X-Transfer-Id", id);
            var receipt = await phone.GetFromJsonAsync<JsonElement>("/api/receipt");
            Check(receipt.GetProperty("size").GetInt64() == 6 && (await UploadOne(6)).IsSuccessStatusCode &&
                received.Count == 1, "Native retries use the existing receipt");
            Check((await phone.PostAsync("/api/disconnect", null)).IsSuccessStatusCode &&
                (await phone.GetAsync("/api/status")).StatusCode == HttpStatusCode.Unauthorized,
                "Revocation invalidates native authentication");
            using var android = await Pair(address, code, "Bridge/0.5 Android");
            Check(server.Devices().Single().Name.StartsWith("Android"), "Native Android label");
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(inbox)) Directory.Delete(inbox, recursive: true);
        }
    }
}
