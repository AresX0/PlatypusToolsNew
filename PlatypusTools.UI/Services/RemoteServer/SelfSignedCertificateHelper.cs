using System;
using System.IO;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using PlatypusTools.Core.Services;

namespace PlatypusTools.UI.Services.RemoteServer;

/// <summary>
/// Generates and caches a self-signed X.509 certificate for the Platypus Remote Server HTTPS endpoint.
/// This eliminates the dependency on 'dotnet dev-certs https' which requires the .NET SDK.
/// The certificate is stored in %APPDATA%\PlatypusTools\ and reused until it expires.
/// </summary>
public static class SelfSignedCertificateHelper
{
    private static readonly string CertDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "PlatypusTools");

    private static readonly string CertPath = Path.Combine(CertDirectory, "server-cert.pfx");
    private static readonly string OriginCertificatePath = Path.Combine(CertDirectory, "server-cert.pem");
    private static readonly object CertLock = new();

    // Certificate is valid for 2 years
    private const int CertValidityDays = 730;

    // Renew when less than 30 days remain
    private const int CertRenewThresholdDays = 30;

    /// <summary>
    /// Gets or creates a self-signed certificate for the HTTPS server.
    /// The certificate is cached on disk and reused until near expiry.
    /// </summary>
    public static X509Certificate2 GetOrCreateCertificate()
    {
        lock (CertLock)
        {
            Directory.CreateDirectory(CertDirectory);

            // Try to load existing certificate
            if (File.Exists(CertPath))
            {
                try
                {
                    // X509CertificateLoader replaces obsolete X509Certificate2 ctor (SYSLIB0057).
                    var existing = X509CertificateLoader.LoadPkcs12FromFile(
                        CertPath, (string?)null, X509KeyStorageFlags.Exportable);
                    if (existing.NotAfter > DateTime.UtcNow.AddDays(CertRenewThresholdDays))
                    {
                        SynchronizeOriginCertificate(existing);
                        return existing;
                    }
                    existing.Dispose();
                }
                catch (CryptographicException ex)
                {
                    SimpleLogger.Warn($"Cached remote-server certificate is unreadable: {ex.Message}");
                }
            }

            var cert = CreateSelfSignedCertificate();
            try
            {
                SaveCertificate(cert);
                SynchronizeOriginCertificate(cert);
                return cert;
            }
            catch
            {
                cert.Dispose();
                throw;
            }
        }
    }

    /// <summary>
    /// Exports only the public certificate used to verify the tunnel's local HTTPS origin.
    /// </summary>
    public static string EnsureOriginCertificate()
    {
        lock (CertLock)
        {
            using var cert = GetOrCreateCertificate();
            WriteOriginCertificate(cert, OriginCertificatePath);
            return OriginCertificatePath;
        }
    }

    internal static void WriteOriginCertificate(X509Certificate2 cert, string path)
    {
        var temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporaryPath, cert.ExportCertificatePem());
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
                File.Delete(temporaryPath);
        }
    }

    private static void SynchronizeOriginCertificate(X509Certificate2 cert)
    {
        if (!File.Exists(OriginCertificatePath))
            return;

        try
        {
            WriteOriginCertificate(cert, OriginCertificatePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            SimpleLogger.Warn($"Could not update the tunnel origin certificate: {ex.Message}");
        }
    }

    private static X509Certificate2 CreateSelfSignedCertificate()
    {
        var subjectName = new X500DistinguishedName("CN=PlatypusTools Remote Server");

        using var rsa = RSA.Create(2048);

        var request = new CertificateRequest(subjectName, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);

        // Key usage: Digital Signature, Key Encipherment
        request.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                critical: true));

        // Enhanced key usage: Server Authentication
        request.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") }, // serverAuth
                critical: false));

        // Subject Alternative Names — localhost + common LAN patterns
        var sanBuilder = new SubjectAlternativeNameBuilder();
        sanBuilder.AddDnsName("localhost");
        sanBuilder.AddDnsName(Environment.MachineName);
        sanBuilder.AddIpAddress(System.Net.IPAddress.Loopback);       // 127.0.0.1
        sanBuilder.AddIpAddress(System.Net.IPAddress.IPv6Loopback);   // ::1
        request.CertificateExtensions.Add(sanBuilder.Build());

        var notBefore = DateTimeOffset.UtcNow.AddDays(-1);
        var notAfter = DateTimeOffset.UtcNow.AddDays(CertValidityDays);

        var cert = request.CreateSelfSigned(notBefore, notAfter);

        // On Windows, export and re-import to make the private key persist properly.
        // X509CertificateLoader replaces obsolete X509Certificate2 ctor (SYSLIB0057).
        return X509CertificateLoader.LoadPkcs12(
            cert.Export(X509ContentType.Pfx),
            (string?)null,
            X509KeyStorageFlags.Exportable);
    }

    private static void SaveCertificate(X509Certificate2 cert)
    {
        var pfxBytes = cert.Export(X509ContentType.Pfx);
        File.WriteAllBytes(CertPath, pfxBytes);
    }

    /// <summary>
    /// Deletes any cached certificate, forcing regeneration on next use.
    /// </summary>
    public static void DeleteCertificate()
    {
        lock (CertLock)
        {
            try
            {
                if (File.Exists(CertPath))
                    File.Delete(CertPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                SimpleLogger.Warn($"Could not delete the cached remote-server certificate: {ex.Message}");
            }
        }
    }
}
