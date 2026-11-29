using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.UI.Services.RemoteServer;
using PlatypusTools.UI.Services.Vault;

namespace PlatypusTools.Core.Tests;

[TestClass]
public sealed class RemoteVaultMfaTests
{
    [TestMethod]
    public async Task TotpIsRequiredBeforeTheEmbeddedVaultIsUnlocked()
    {
        using var fixture = new Fixture();
        var (secret, _) = fixture.Mfa.BeginTotpSetup(Fixture.Password);
        Assert.IsTrue(fixture.Mfa.FinalizeTotpSetup(Fixture.Password, TotpService.GenerateCode(secret)));
        var bridge = fixture.CreateBridge();

        Assert.IsTrue(await bridge.UnlockAsync(Fixture.Password));
        Assert.IsTrue(bridge.IsMfaPending);
        Assert.IsFalse(bridge.IsUnlocked);
        Assert.IsFalse(bridge.VerifyMfa("not-a-code"));
        Assert.IsTrue(bridge.VerifyMfa(TotpService.GenerateCode(secret)));
        Assert.IsTrue(bridge.IsUnlocked);
        bridge.Lock();
    }

    [DataTestMethod]
    [DataRow(MfaType.WindowsHello)]
    [DataRow(MfaType.Both)]
    public async Task WindowsHelloRequirementsCannotBeBypassed(MfaType type)
    {
        using var fixture = new Fixture();
        fixture.Mfa.SaveConfig(new VaultMfaConfig { Enabled = true, Type = type });
        var bridge = fixture.CreateBridge();

        Assert.IsFalse(bridge.GetStatus().MfaSupportedRemotely);
        Assert.IsFalse(await bridge.UnlockAsync(Fixture.Password));
        Assert.IsFalse(bridge.VerifyMfa("123456"));
        Assert.IsFalse(bridge.IsUnlocked);
    }

    [TestMethod]
    public async Task InvalidOrChangedMfaConfigurationLocksTheEmbeddedVault()
    {
        using var fixture = new Fixture();
        var bridge = fixture.CreateBridge();
        Assert.IsTrue(await bridge.UnlockAsync(Fixture.Password));
        Assert.IsTrue(bridge.IsUnlocked);

        File.WriteAllText(fixture.MfaPath, "{");

        Assert.IsFalse(bridge.IsUnlocked);
        Assert.IsFalse(await bridge.UnlockAsync(Fixture.Password));
        Assert.IsTrue(bridge.GetStatus().MfaRequired);
        Assert.IsFalse(bridge.GetStatus().MfaSupportedRemotely);
    }

    private sealed class Fixture : IDisposable
    {
        public const string Password = "test-password";
        private readonly string _directory = Path.Combine(Path.GetTempPath(), "platypus-remote-vault-tests", Guid.NewGuid().ToString("N"));
        private string VaultPath => Path.Combine(_directory, "vault.encrypted");
        public string MfaPath => Path.Combine(_directory, "mfa_config.json");
        public VaultMfaService Mfa { get; }

        public Fixture()
        {
            Directory.CreateDirectory(_directory);
            Mfa = new VaultMfaService(MfaPath);
            const int iterations = 1000;
            var salt = RandomNumberGenerator.GetBytes(32);
            var iv = RandomNumberGenerator.GetBytes(16);
            var keys = Rfc2898DeriveBytes.Pbkdf2(Password, salt, iterations, HashAlgorithmName.SHA256, 64);
            using var aes = Aes.Create();
            aes.Key = keys[..32];
            aes.IV = iv;
            using var encryptor = aes.CreateEncryptor();
            var plaintext = Encoding.UTF8.GetBytes("""{"items":[],"folders":[],"authenticatorEntries":[]}""");
            var ciphertext = encryptor.TransformFinalBlock(plaintext, 0, plaintext.Length);
            using var hmac = new HMACSHA256(keys[32..]);
            File.WriteAllText(VaultPath, JsonSerializer.Serialize(new
            {
                version = 1,
                salt = Convert.ToBase64String(salt),
                iv = Convert.ToBase64String(iv),
                data = Convert.ToBase64String(ciphertext),
                hash = Convert.ToBase64String(hmac.ComputeHash(ciphertext)),
                kdfIterations = iterations
            }));
            CryptographicOperations.ZeroMemory(keys);
        }

        public VaultServiceBridge CreateBridge() => new(new EncryptedVaultService(), Mfa, VaultPath);

        public void Dispose()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }
}
