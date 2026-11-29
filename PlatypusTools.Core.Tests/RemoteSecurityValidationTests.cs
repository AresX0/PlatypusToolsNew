using System;
using System.IO;
using System.Linq;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.UI.Services;
using PlatypusTools.UI.Services.ClipboardSync;
using PlatypusTools.UI.Services.Plugins;
using PlatypusTools.UI.Services.RemoteServer;

namespace PlatypusTools.Core.Tests;

[TestClass]
public class RemoteSecurityValidationTests
{
    [TestMethod]
    public void ClipboardRejectsUntrustedOrMismatchedCertificates()
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=peer", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        var pin = SHA256.HashData(certificate.RawData);
        var wrongPin = new byte[32];

        Assert.IsTrue(EncryptedClipboardSyncService.IsCertificateTrusted(certificate, SslPolicyErrors.None, null));
        Assert.IsFalse(EncryptedClipboardSyncService.IsCertificateTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, null));
        Assert.IsTrue(EncryptedClipboardSyncService.IsCertificateTrusted(certificate, SslPolicyErrors.RemoteCertificateChainErrors, pin));
        Assert.IsFalse(EncryptedClipboardSyncService.IsCertificateTrusted(certificate, SslPolicyErrors.None, wrongPin));
        Assert.ThrowsException<ArgumentException>(() => EncryptedClipboardSyncService.ParseCertificatePin("bad"));
        CollectionAssert.AreEqual(pin, EncryptedClipboardSyncService.ParseCertificatePin(Convert.ToHexString(pin)));
    }

    [TestMethod]
    public void CloudflareTunnelUsesTheOriginCertificateForBothModes()
    {
        const string certificate = @"C:\test folder\origin.pem";
        var quick = CloudflareTunnelService.CreateUrlTunnelStartInfo("cloudflared.exe", 47392, certificate);
        CollectionAssert.AreEqual(new[]
        {
            "tunnel", "--url", "https://localhost:47392", "--origin-ca-pool", certificate
        }, quick.ArgumentList.ToArray());

        var named = CloudflareTunnelService.CreateNamedTunnelConfig(
            "test-tunnel", @"C:\test folder\credentials.json", "example.test", 47392, certificate);
        StringAssert.Contains(named, "caPool: \"C:/test folder/origin.pem\"");
        StringAssert.Contains(named, "originServerName: localhost");
        Assert.IsFalse(named.Contains("noTLSVerify", StringComparison.OrdinalIgnoreCase));

        var fallback = CloudflareTunnelService.CreateUrlTunnelStartInfo(
            "cloudflared.exe", 47392, certificate, "example.test");
        CollectionAssert.AreEqual(new[]
        {
            "tunnel", "--url", "https://localhost:47392", "--origin-ca-pool", certificate,
            "--hostname", "example.test"
        }, fallback.ArgumentList.ToArray());
    }

    [TestMethod]
    public void OriginCertificateExportContainsOnlyTheCurrentPublicCertificate()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"platypus-origin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "origin.pem");
        try
        {
            using var firstKey = RSA.Create(2048);
            var firstRequest = new CertificateRequest("CN=first", firstKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var first = firstRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
            SelfSignedCertificateHelper.WriteOriginCertificate(first, path);

            using var secondKey = RSA.Create(2048);
            var secondRequest = new CertificateRequest("CN=second", secondKey, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var second = secondRequest.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
            SelfSignedCertificateHelper.WriteOriginCertificate(second, path);

            using var exported = X509Certificate2.CreateFromPem(File.ReadAllText(path));
            Assert.AreEqual(second.Thumbprint, exported.Thumbprint);
            Assert.IsFalse(exported.HasPrivateKey);
            Assert.IsFalse(File.ReadAllText(path).Contains("PRIVATE KEY", StringComparison.Ordinal));
        }
        finally
        {
            File.Delete(path);
            Directory.Delete(directory);
        }
    }

    [TestMethod]
    public async Task PluginRegistryRejectsTraversalAndMissingHashBeforeDownload()
    {
        var service = new PluginRegistryService();
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => service.InstallAsync(new PluginRegistryEntry
        {
            Id = "..\\outside",
            Version = "1.0",
            DownloadUrl = "https://example.invalid/plugin.dll",
            Sha256 = new string('a', 64)
        }));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => service.InstallAsync(new PluginRegistryEntry
        {
            Id = "plugin",
            Version = "1.0",
            DownloadUrl = "https://example.invalid/plugin.dll"
        }));
    }
}
