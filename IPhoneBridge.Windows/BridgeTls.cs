using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace IPhoneBridge.Windows;

// The owner keeps the certificate alive until Kestrel has finished shutting down.
public sealed class BridgeTls : IDisposable
{
    public string Host { get; }
    public X509Certificate2 Certificate { get; }

    public BridgeTls(string host, X509Certificate2 certificate)
    {
        Host = host.Trim().ToLowerInvariant();
        Certificate = certificate;
        Validate();
    }

    public void Validate(IPAddress? address = null)
    {
        if (Host.Length is 0 or > 253 || !Host.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.') ||
            Uri.CheckHostName(Host) is not (UriHostNameType.Dns or UriHostNameType.IPv4) || Host.EndsWith('.'))
            throw new InvalidOperationException("請填入憑證對應的完整主機名稱或 IPv4，無須加上 https:// 或連接埠。");
        if (IPAddress.TryParse(Host, out var ip) && (ip.ToString() != Host || (address != null && !ip.Equals(address))))
            throw new InvalidOperationException("憑證使用的 IP 與選定的接收網路不符，請重新選擇網卡或更新主機名稱。");
        if (!Certificate.HasPrivateKey)
            throw new InvalidOperationException("這份憑證沒有可用的私密金鑰，請選擇包含私密金鑰的伺服器憑證。");
        if (Certificate.NotBefore > DateTime.Now || Certificate.NotAfter <= DateTime.Now)
            throw new InvalidOperationException("憑證尚未生效或已過期。");
        if (Certificate.Extensions.OfType<X509BasicConstraintsExtension>().Any(ext => ext.CertificateAuthority))
            throw new InvalidOperationException("請使用伺服器端憑證，請勿使用憑證授權單位的金鑰。");
        foreach (var eku in Certificate.Extensions.OfType<X509EnhancedKeyUsageExtension>())
            if (!eku.EnhancedKeyUsages.Cast<Oid>().Any(oid => oid.Value == "1.3.6.1.5.5.7.3.1"))
                throw new InvalidOperationException("這份憑證不適用於 TLS 伺服器驗證。");
        if (!Certificate.MatchesHostname(Host, allowWildcards: true, allowCommonName: false))
            throw new InvalidOperationException("憑證的主體別名 (SAN) 與主機名稱或 IP 不相符。");
    }

    public static BridgeTls LoadFile(string host, string path, string password)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
            Path.GetExtension(path).ToLowerInvariant() is not (".pfx" or ".p12"))
            throw new InvalidOperationException("請選擇本機的 .pfx 或 .p12 憑證檔。");
        // Schannel requires a key container. Do not persist, export or install the imported key.
        var cert = X509CertificateLoader.LoadPkcs12FromFile(path, password, X509KeyStorageFlags.UserKeySet);
        try { return new BridgeTls(host, cert); }
        catch { cert.Dispose(); throw; }
    }

    public static BridgeTls LoadFromStore(string host, string thumbprint)
    {
        using var store = new X509Store(StoreName.My, StoreLocation.CurrentUser);
        store.Open(OpenFlags.ReadOnly | OpenFlags.OpenExistingOnly);
        X509Certificate2? chosen = null;
        foreach (var c in store.Certificates)
        {
            if (chosen == null && c.Thumbprint.Equals(thumbprint, StringComparison.OrdinalIgnoreCase)) chosen = c;
            else c.Dispose();
        }
        if (chosen == null) throw new InvalidOperationException("在目前帳號的個人憑證中找不到原本的憑證。");
        try { return new BridgeTls(host, chosen); }
        catch { chosen.Dispose(); throw; }
    }

    public void Dispose() => Certificate.Dispose();
}
