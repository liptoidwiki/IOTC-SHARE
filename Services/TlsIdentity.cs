using System.Net.Security;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace IOTC_Share.Services;

/// <summary>Creates a local self-signed identity and validates a peer certificate against a previously paired SHA-256 fingerprint.</summary>
public static class TlsIdentity
{
    private static string Root => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "IOTC_Share", "identity");
    public static X509Certificate2 LoadOrCreate()
    {
        Directory.CreateDirectory(Root); string path = Path.Combine(Root, "device.pfx");
        if (File.Exists(path)) return new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
        using var rsa = RSA.Create(3072);
        var req = new CertificateRequest($"CN=IOTC-{Environment.MachineName}", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, false));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, false));
        using var cert = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(5));
        File.WriteAllBytes(path, cert.Export(X509ContentType.Pfx));
        return new X509Certificate2(path, (string?)null, X509KeyStorageFlags.Exportable | X509KeyStorageFlags.EphemeralKeySet);
    }
    public static string Fingerprint(X509Certificate2 certificate) => Convert.ToHexString(SHA256.HashData(certificate.RawData));
    public static SslClientAuthenticationOptions CreateClientOptions(string targetHost, string trustedFingerprint) => new()
    {
        TargetHost = targetHost,
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        CertificateRevocationCheckMode = X509RevocationMode.NoCheck,
        RemoteCertificateValidationCallback = (_, cert, _, _) => cert is X509Certificate2 c &&
            CryptographicOperations.FixedTimeEquals(Convert.FromHexString(Fingerprint(c)), Convert.FromHexString(trustedFingerprint.Replace(":", "").Trim()))
    };
    public static SslServerAuthenticationOptions CreateServerOptions(X509Certificate2 identity) => new()
    {
        ServerCertificate = identity,
        EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
        ClientCertificateRequired = false
    };
}
