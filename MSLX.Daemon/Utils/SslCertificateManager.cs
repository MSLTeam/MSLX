using Microsoft.AspNetCore.Mvc.Rendering;
using MSLX.Daemon.Utils.ConfigUtils;
using System.Net;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MSLX.Daemon.Utils
{
    public static class SslCertificateManager
    {
        private static X509Certificate2? _cachedCert;
        private static readonly object _lock = new object();
        public static string? CurrentSubject { get { lock (_lock) return _cachedCert?.Subject; } }
        
        internal static X509Certificate2 LoadCertificate(string certificatePem, string privateKeyPem)
        {
            using var certificate = X509Certificate2.CreateFromPem(certificatePem, privateKeyPem);
            return X509CertificateLoader.LoadPkcs12(certificate.Export(X509ContentType.Pkcs12), null);
        }

        internal static void ReplaceCertificate(X509Certificate2 certificate)
        {
            lock (_lock)
            {
                // 握手可能仍持有旧证书。等它不再被引用后，由运行时释放证书句柄。
                Volatile.Write(ref _cachedCert, certificate);
            }
        }

        public static X509Certificate2? GetCertificate()
        {
            var certificate = Volatile.Read(ref _cachedCert);
            if (certificate != null)
                return certificate;

            lock (_lock)
            {
                if (_cachedCert == null)
                    ReloadCertificate();
                return _cachedCert;
            }
        }

        internal static bool TryReloadCertificate(string expectedSha256Fingerprint)
        {
            lock (_lock)
            {
                X509Certificate2? certificate = null;
                try
                {
                    var (pemPath, keyPath) = GetCertificatePaths();
                    certificate = LoadCertificate(File.ReadAllText(pemPath), File.ReadAllText(keyPath));
                    var fingerprint = certificate.GetCertHashString(HashAlgorithmName.SHA256);
                    if (!string.Equals(fingerprint, expectedSha256Fingerprint, StringComparison.OrdinalIgnoreCase))
                        return false;

                    if (_cachedCert?.GetCertHashString(HashAlgorithmName.SHA256) != fingerprint)
                    {
                        ReplaceCertificate(certificate);
                        certificate = null;
                    }
                    return true;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or ArgumentException)
                {
                    Console.WriteLine($"[SSL Manager] 无法重载自定义证书: {ex.Message}");
                    return false;
                }
                finally
                {
                    certificate?.Dispose();
                }
            }
        }

        private static (string PemPath, string KeyPath) GetCertificatePaths()
        {
            string certDir = Path.Combine(IConfigBase.GetAppConfigPath(), "certs");
            return (Path.Combine(certDir, "server.pem"), Path.Combine(certDir, "server.key"));
        }

        public static void ReloadCertificate()
        {
            lock (_lock)
            {
                var (pemPath, keyPath) = GetCertificatePaths();

                bool loadSuccess = false;

                // 自定义证书
                if (File.Exists(pemPath) && File.Exists(keyPath))
                {
                    try
                    {
                        ReplaceCertificate(LoadCertificate(File.ReadAllText(pemPath), File.ReadAllText(keyPath)));
                        loadSuccess = true;
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"[SSL Manager] 重新加载自定义证书失败，将启用临时证书: {ex.Message}");
                    }
                }
                else
                {
                    Console.WriteLine("[SSL Manager] 未找到自定义证书文件，将生成临时证书...");
                }

                // 临时证书
                if (!loadSuccess)
                {
                    ReplaceCertificate(GenerateFallbackCertificate());
                }
            }
        }
        
        private static X509Certificate2 GenerateFallbackCertificate()
        {
            using var rsa = RSA.Create(2048);
            var dnBuilder = new X500DistinguishedNameBuilder();
            
            dnBuilder.AddCommonName("MSLX Emergency Temporary Certificate");
            
            dnBuilder.AddOrganizationName("净善宫");
            dnBuilder.AddOrganizationalUnitName("纳西妲最可爱啦!");
            dnBuilder.AddLocalityName("Sumeru");
            dnBuilder.AddCountryOrRegion("CN");
            var req = new CertificateRequest(
                dnBuilder.Build(),
                rsa,
                HashAlgorithmName.SHA256,
                RSASignaturePadding.Pkcs1);

            // 把本地回环签进去
            var sanBuilder = new SubjectAlternativeNameBuilder();
            sanBuilder.AddDnsName("localhost");
            sanBuilder.AddIpAddress(IPAddress.Loopback);
            req.CertificateExtensions.Add(sanBuilder.Build());

            using var cert = req.CreateSelfSigned(
                DateTimeOffset.UtcNow.AddDays(-1),
                DateTimeOffset.UtcNow.AddMonths(1));
            
            return new X509Certificate2(cert.Export(X509ContentType.Pkcs12));
        }
    }
}
