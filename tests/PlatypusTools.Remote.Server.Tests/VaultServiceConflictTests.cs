using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Remote.Server.Models;
using PlatypusTools.Remote.Server.Services;

namespace PlatypusTools.Remote.Server.Tests;

[TestClass]
public sealed class VaultServiceConflictTests
{
    [TestMethod]
    public void RejectsStaleWriteAndPreservesCommittedVaultUpdate()
    {
        using var fixture = new VaultFixture();
        using var first = new VaultService(NullLogger<VaultService>.Instance, fixture.Path);
        using var second = new VaultService(NullLogger<VaultService>.Instance, fixture.Path);

        Assert.IsTrue(first.Unlock(VaultFixture.Password));
        Assert.IsTrue(second.Unlock(VaultFixture.Password));
        first.AddItem(new AddVaultItemRequest { Type = 2, Name = "First writer" });

        Assert.ThrowsException<VaultWriteConflictException>(() =>
            second.AddItem(new AddVaultItemRequest { Type = 2, Name = "Stale writer" }));

        Assert.IsFalse(second.IsUnlocked);
        Assert.AreEqual(1, first.GetItems().Count);
        Assert.AreEqual("First writer", first.GetItems()[0].Name);
    }

    [TestMethod]
    public void TotpMfaMustBeVerifiedBeforeUnlocking()
    {
        using var fixture = new VaultFixture();
        fixture.ConfigureMfa(type: 1);
        using var service = new VaultService(NullLogger<VaultService>.Instance, fixture.Path);

        Assert.IsTrue(service.GetStatus().MfaRequired);
        Assert.IsTrue(service.GetStatus().MfaSupportedRemotely);
        Assert.IsFalse(service.Unlock(VaultFixture.Password));
        Assert.IsFalse(service.Unlock(VaultFixture.Password, "not-a-code"));
        Assert.IsFalse(service.IsUnlocked);
        Assert.IsTrue(service.Unlock(VaultFixture.Password, service.GenerateTotpCode(VaultFixture.TotpSecret)));
        Assert.IsTrue(service.IsUnlocked);
    }

    [DataTestMethod]
    [DataRow(2)]
    [DataRow(3)]
    public void WindowsHelloMfaCannotBeBypassedRemotely(int type)
    {
        using var fixture = new VaultFixture();
        fixture.ConfigureMfa(type);
        using var service = new VaultService(NullLogger<VaultService>.Instance, fixture.Path);

        Assert.IsTrue(service.GetStatus().MfaRequired);
        Assert.IsFalse(service.GetStatus().MfaSupportedRemotely);
        Assert.IsFalse(service.Unlock(VaultFixture.Password, service.GenerateTotpCode(VaultFixture.TotpSecret)));
        Assert.IsFalse(service.IsUnlocked);
    }

    [DataTestMethod]
    [DataRow("{")]
    [DataRow("{}")]
    [DataRow("null")]
    public void InvalidMfaConfigurationFailsClosed(string configuration)
    {
        using var fixture = new VaultFixture();
        File.WriteAllText(fixture.MfaPath, configuration);
        using var service = new VaultService(NullLogger<VaultService>.Instance, fixture.Path);

        Assert.IsTrue(service.GetStatus().MfaRequired);
        Assert.IsFalse(service.GetStatus().MfaSupportedRemotely);
        Assert.IsFalse(service.Unlock(VaultFixture.Password, "123456"));
    }

    [TestMethod]
    public void ChangingMfaConfigurationLocksAnExistingRemoteSession()
    {
        using var fixture = new VaultFixture();
        using var service = new VaultService(NullLogger<VaultService>.Instance, fixture.Path);
        Assert.IsTrue(service.Unlock(VaultFixture.Password));

        fixture.ConfigureMfa(type: 1);

        Assert.ThrowsException<VaultLockedException>(() => service.GetItems());
        Assert.IsFalse(service.IsUnlocked);
        Assert.IsTrue(service.GetStatus().MfaRequired);
    }

    private sealed class VaultFixture : IDisposable
    {
        public const string Password = "test-password";
        public const string TotpSecret = "JBSWY3DPEHPK3PXP";
        private readonly string _directory = System.IO.Path.Combine(
            AppContext.BaseDirectory,
            "vault-test-data",
            Guid.NewGuid().ToString("N"));
        public string Path => System.IO.Path.Combine(_directory, "vault.encrypted");
        public string MfaPath => System.IO.Path.Combine(_directory, "mfa_config.json");

        public VaultFixture()
        {
            Directory.CreateDirectory(_directory);
            CreateEncryptedVault(Path);
        }

        public void ConfigureMfa(int type)
        {
            var salt = RandomNumberGenerator.GetBytes(32);
            var iv = RandomNumberGenerator.GetBytes(16);
            var key = Rfc2898DeriveBytes.Pbkdf2(Password, salt, 600000, HashAlgorithmName.SHA256, 32);
            using var aes = Aes.Create();
            aes.Key = key;
            aes.IV = iv;
            using var encryptor = aes.CreateEncryptor();
            var secretBytes = Encoding.UTF8.GetBytes(TotpSecret);
            var ciphertext = encryptor.TransformFinalBlock(secretBytes, 0, secretBytes.Length);
            File.WriteAllText(MfaPath, JsonSerializer.Serialize(new
            {
                enabled = true,
                type,
                encryptedTotpSecret = Convert.ToBase64String(ciphertext),
                totpSalt = Convert.ToBase64String(salt),
                totpIv = Convert.ToBase64String(iv)
            }));
            CryptographicOperations.ZeroMemory(key);
        }

        private static void CreateEncryptedVault(string path)
        {
            const int iterations = 1000;
            var salt = RandomNumberGenerator.GetBytes(32);
            var iv = RandomNumberGenerator.GetBytes(16);
            var keys = Rfc2898DeriveBytes.Pbkdf2(
                Encoding.UTF8.GetBytes(Password),
                salt,
                iterations,
                HashAlgorithmName.SHA256,
                64);
            var plaintext = Encoding.UTF8.GetBytes(
                """{"items":[],"folders":[],"authenticatorEntries":[]}""");

            byte[] ciphertext;
            using (var aes = Aes.Create())
            {
                aes.Key = keys[..32];
                aes.IV = iv;
                aes.Mode = CipherMode.CBC;
                aes.Padding = PaddingMode.PKCS7;
                using var encryptor = aes.CreateEncryptor();
                ciphertext = encryptor.TransformFinalBlock(plaintext, 0, plaintext.Length);
            }

            byte[] hash;
            using (var hmac = new HMACSHA256(keys[32..]))
                hash = hmac.ComputeHash(ciphertext);

            var encryptedVault = new
            {
                version = 1,
                salt = Convert.ToBase64String(salt),
                iv = Convert.ToBase64String(iv),
                data = Convert.ToBase64String(ciphertext),
                hash = Convert.ToBase64String(hash),
                kdfIterations = iterations
            };
            File.WriteAllText(path, JsonSerializer.Serialize(encryptedVault));
            CryptographicOperations.ZeroMemory(keys);
        }

        public void Dispose()
        {
            if (Directory.Exists(_directory))
                Directory.Delete(_directory, recursive: true);
        }
    }
}
