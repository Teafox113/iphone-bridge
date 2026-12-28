using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using IPhoneBridge.Windows;

internal static class FeatureChecks
{
    internal static void Check(bool passed, string title)
    {
        if (!passed) throw new Exception(title);
        Console.WriteLine("OK  " + title);
    }

    internal static async Task<HttpClient> Pair(string address, string code, string name, SocketsHttpHandler? handler = null)
    {
        var client = new HttpClient(handler ?? new() { UseProxy = false }) { BaseAddress = new Uri(address) };
        client.DefaultRequestHeaders.Add("Origin", address.TrimEnd('/'));
        client.DefaultRequestHeaders.Add("User-Agent", name);
        using var paired = await client.PostAsJsonAsync("/api/connect", new { code });
        var auth = await paired.EnsureSuccessStatusCode().Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Add("X-Session-Key", auth.GetProperty("token").GetString());
        return client;
    }

    internal static async Task Upload(HttpClient client, string name, int index = 1, int count = 1, bool capture = false)
    {
        var bytes = new byte[] { 255, 216, 255, 224, 255, 217 };
        using var form = new MultipartFormDataContent();
        form.Add(new ByteArrayContent(bytes), "file", name);
        using var upload = new HttpRequestMessage(HttpMethod.Post, "/api/upload") { Content = form };
        var id = Guid.NewGuid().ToString("N");
        upload.Headers.Add("X-Transfer-Id", id);
        upload.Headers.Add("X-File-Size", bytes.Length.ToString());
        upload.Headers.Add("X-Batch-Count", count.ToString());
        upload.Headers.Add("X-Batch-Index", index.ToString());
        upload.Headers.Add("X-Batch-Bytes", (count * bytes.Length).ToString());
        upload.Headers.Add("X-Batch-Sent", ((index - 1) * bytes.Length).ToString());
        if (capture) upload.Headers.Add("X-Quick-Capture", "1");
        using var response = await client.SendAsync(upload);
        response.EnsureSuccessStatusCode();
        using var receipt = new HttpRequestMessage(HttpMethod.Get, "/api/receipt");
        receipt.Headers.Add("X-Transfer-Id", id);
        using var confirmed = await client.SendAsync(receipt);
        if (confirmed.StatusCode != HttpStatusCode.OK) throw new Exception("Missing receipt: " + name);
    }

    internal static async Task Run(string root)
    {
        // Only this HTTP client trusts the temporary test issuer. No changes to OS trust.
        using var caKey = RSA.Create(2048);
        var issuer = new CertificateRequest("CN=Bridge test issuer", caKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        issuer.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        issuer.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign, true));
        var now = DateTimeOffset.UtcNow;
        using var ca = issuer.CreateSelfSigned(now.AddHours(-1), now.AddHours(2));
        using var leafKey = RSA.Create(2048);
        var leaf = new CertificateRequest("CN=Loopback", leafKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var san = new SubjectAlternativeNameBuilder();
        san.AddIpAddress(IPAddress.Loopback);
        leaf.CertificateExtensions.Add(san.Build());
        leaf.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
        using var issued = leaf.Create(ca, now.AddMinutes(-5), now.AddMinutes(45), RandomNumberGenerator.GetBytes(16));
        using var keyPair = issued.CopyWithPrivateKey(leafKey);
        var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(20));
        var path = Path.Combine(root, "loopback.pfx");
        var inbox = Path.Combine(root, "classified");
        var code = RandomNumberGenerator.GetInt32(100000000).ToString("D8");
        var server = new LocalTransferServer();
        var saved = new List<ReceivedFile>();
        server.FileReceived += file => saved.Add(file);
        try
        {
            await File.WriteAllBytesAsync(path, keyPair.Export(X509ContentType.Pfx, password));
            using var tls = BridgeTls.LoadFile("127.0.0.1", path, password);
            bool rejected = false;
            try { using var mismatch = BridgeTls.LoadFile("invalid.example", path, password); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "HTTPS refuses a name missing from the certificate SAN");
            rejected = false;
            try { tls.Validate(IPAddress.Parse("127.0.0.2")); }
            catch (InvalidOperationException) { rejected = true; }
            Check(rejected, "HTTPS refuses a mismatched listening IP");
            foreach (var layout in new[] { FolderLayout.DateThenType, FolderLayout.Date, FolderLayout.Type })
            {
                var address = (await server.StartAsync(inbox, code, [IPAddress.Loopback], "gba", layout, tls)).Single();
                if (!address.StartsWith("https://127.0.0.1:")) throw new Exception("Expected HTTPS address");
                var handler = new SocketsHttpHandler { UseProxy = false };
                handler.SslOptions.CertificateChainPolicy = new X509ChainPolicy
                {
                    TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck
                };
                handler.SslOptions.CertificateChainPolicy.CustomTrustStore.Add(ca);
                using var phone = await Pair(address, code, "iPhone", handler);
                await Upload(phone, "測試.HEIC");
                var photo = saved.Last();
                var date = photo.Time.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
                var expected = layout == FolderLayout.DateThenType ? Path.Combine(inbox, date, "照片")
                    : layout == FolderLayout.Date ? Path.Combine(inbox, date) : Path.Combine(inbox, "照片");
                Check(photo.FilePath == Path.Combine(expected, "測試.HEIC") && File.Exists(photo.FilePath),
                    "TLS pairing, classified upload and retry receipt: " + layout);
                if (layout == FolderLayout.Type)
                {
                    await Upload(phone, "測試.HEIC");
                    Check(saved.Last().Name == "測試 (2).HEIC", "Categorized duplicate preserves original");
                    foreach (var (ext, category) in new[] { ("mov", "影片"), ("m4a", "音訊"), ("pdf", "文件"), ("bin", "其他") })
                    {
                        await Upload(phone, "test." + ext);
                        Check(saved.Last().FilePath == Path.Combine(inbox, category, "test." + ext), "Category " + category);
                    }
                }
                await server.StopAsync();
            }
        }
        finally
        {
            await server.StopAsync();
            File.Delete(path);
            if (Directory.Exists(inbox)) Directory.Delete(inbox, recursive: true);
        }
    }
}
