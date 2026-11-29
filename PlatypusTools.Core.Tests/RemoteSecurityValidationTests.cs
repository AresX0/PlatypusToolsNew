using System;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.UI.Services.ClipboardSync;
using PlatypusTools.UI.Services.Plugins;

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
