using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Security;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace PlatypusTools.UI.Services.ClipboardSync
{
    // E2E encrypted clipboard payload using AES-GCM with a pre-shared 32-byte key.
    // Sends to peer Remote.Server's /api/v1/clipboard endpoint; payload is opaque base64 — server stores latest blob in memory only.
    public class EncryptedClipboardSyncService
    {
        private static readonly Lazy<EncryptedClipboardSyncService> _instance = new(() => new EncryptedClipboardSyncService());
        public static EncryptedClipboardSyncService Instance => _instance.Value;

        internal static byte[]? ParseCertificatePin(string? fingerprint)
        {
            if (string.IsNullOrWhiteSpace(fingerprint)) return null;
            try
            {
                var pin = Convert.FromHexString(fingerprint.Replace(":", "").Replace(" ", ""));
                if (pin.Length == 32) return pin;
            }
            catch (FormatException) { }
            throw new ArgumentException("The certificate fingerprint must be a SHA-256 fingerprint (64 hexadecimal digits).");
        }

        internal static bool IsCertificateTrusted(X509Certificate2? certificate, SslPolicyErrors errors, byte[]? pin)
        {
            if (pin == null) return errors == SslPolicyErrors.None;
            if (certificate == null) return false;
            var now = DateTime.UtcNow;
            if (now < certificate.NotBefore.ToUniversalTime() || now > certificate.NotAfter.ToUniversalTime())
                return false;
            return CryptographicOperations.FixedTimeEquals(SHA256.HashData(certificate.RawData), pin);
        }

        private static HttpClient CreateClient(string peerBaseUrl, string? fingerprint)
        {
            if (!Uri.TryCreate(peerBaseUrl, UriKind.Absolute, out var peer)
                || peer.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(peer.UserInfo))
                throw new ArgumentException("The peer URL must be an HTTPS URL without embedded credentials.");
            var pin = ParseCertificatePin(fingerprint);
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = false,
                ServerCertificateCustomValidationCallback = (_, certificate, _, errors) =>
                    IsCertificateTrusted(certificate, errors, pin)
            };
            return new HttpClient(handler, disposeHandler: true) { Timeout = TimeSpan.FromSeconds(15) };
        }

        public string KeyFilePath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PlatypusTools", "clipboard-key.bin");

        public byte[] LoadOrCreateKey()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(KeyFilePath)!);
                if (File.Exists(KeyFilePath))
                {
                    var k = File.ReadAllBytes(KeyFilePath);
                    if (k.Length == 32) return k;
                }
            }
            catch { }
            var key = RandomNumberGenerator.GetBytes(32);
            try { File.WriteAllBytes(KeyFilePath, key); } catch { }
            return key;
        }

        private static (byte[] nonce, byte[] cipher, byte[] tag) Encrypt(byte[] key, byte[] plain)
        {
            var nonce = RandomNumberGenerator.GetBytes(12);
            var cipher = new byte[plain.Length];
            var tag = new byte[16];
            using var gcm = new AesGcm(key, 16);
            gcm.Encrypt(nonce, plain, cipher, tag);
            return (nonce, cipher, tag);
        }

        private static byte[] Decrypt(byte[] key, byte[] nonce, byte[] cipher, byte[] tag)
        {
            var plain = new byte[cipher.Length];
            using var gcm = new AesGcm(key, 16);
            gcm.Decrypt(nonce, cipher, tag, plain);
            return plain;
        }

        public async Task PushAsync(string peerBaseUrl, string apiToken, byte[] key, string text,
            CancellationToken ct = default, string? certificateFingerprint = null)
        {
            using var http = CreateClient(peerBaseUrl, certificateFingerprint);
            var (nonce, cipher, tag) = Encrypt(key, Encoding.UTF8.GetBytes(text));
            var payload = new
            {
                nonce = Convert.ToBase64String(nonce),
                cipher = Convert.ToBase64String(cipher),
                tag = Convert.ToBase64String(tag)
            };
            var json = JsonSerializer.Serialize(payload);
            using var req = new HttpRequestMessage(HttpMethod.Post, peerBaseUrl.TrimEnd('/') + "/api/v1/clipboard")
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
            using var resp = await http.SendAsync(req, ct);
            resp.EnsureSuccessStatusCode();
        }

        public async Task<string?> PullAsync(string peerBaseUrl, string apiToken, byte[] key,
            CancellationToken ct = default, string? certificateFingerprint = null)
        {
            using var http = CreateClient(peerBaseUrl, certificateFingerprint);
            using var req = new HttpRequestMessage(HttpMethod.Get, peerBaseUrl.TrimEnd('/') + "/api/v1/clipboard");
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiToken);
            using var resp = await http.SendAsync(req, ct);
            if (resp.StatusCode == HttpStatusCode.NoContent) return null;
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (!root.TryGetProperty("nonce", out var n) || !root.TryGetProperty("cipher", out var c) || !root.TryGetProperty("tag", out var t))
                return null;
            try
            {
                var plain = Decrypt(key,
                    Convert.FromBase64String(n.GetString() ?? ""),
                    Convert.FromBase64String(c.GetString() ?? ""),
                    Convert.FromBase64String(t.GetString() ?? ""));
                return Encoding.UTF8.GetString(plain);
            }
            catch { return null; }
        }
    }
}
