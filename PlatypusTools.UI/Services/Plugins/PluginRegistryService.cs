using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace PlatypusTools.UI.Services.Plugins
{
    public class PluginRegistryEntry
    {
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("version")] public string Version { get; set; } = "";
        [JsonPropertyName("description")] public string Description { get; set; } = "";
        [JsonPropertyName("author")] public string Author { get; set; } = "";
        [JsonPropertyName("downloadUrl")] public string DownloadUrl { get; set; } = "";
        [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
        [JsonPropertyName("homepage")] public string? Homepage { get; set; }
    }

    // Verifies downloaded plugins against the registry's SHA-256 value.
    public class PluginRegistryService
    {
        private static readonly Lazy<PluginRegistryService> _instance = new(() => new PluginRegistryService());
        public static PluginRegistryService Instance => _instance.Value;

        public string DefaultRegistryUrl { get; set; } =
            "https://raw.githubusercontent.com/AresX0/PlatypusToolsNew/main/plugins/registry.json";

        public string LocalRegistryPath => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PlatypusTools", "plugin-registry.json");

        public string PluginsDir => Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PlatypusTools", "Plugins");

        private static readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(30) };

        public async Task<List<PluginRegistryEntry>> LoadAsync(string? url = null)
        {
            string? json = null;
            try
            {
                json = await _http.GetStringAsync(url ?? DefaultRegistryUrl);
                Directory.CreateDirectory(Path.GetDirectoryName(LocalRegistryPath)!);
                File.WriteAllText(LocalRegistryPath, json);
            }
            catch
            {
                if (File.Exists(LocalRegistryPath)) json = File.ReadAllText(LocalRegistryPath);
            }
            if (string.IsNullOrWhiteSpace(json)) return new();
            try
            {
                return JsonSerializer.Deserialize<List<PluginRegistryEntry>>(json) ?? new();
            }
            catch { return new(); }
        }

        public async Task<string> InstallAsync(PluginRegistryEntry entry)
        {
            ArgumentNullException.ThrowIfNull(entry);
            if (!Regex.IsMatch(entry.Id ?? "", @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z")
                || !Regex.IsMatch(entry.Version ?? "", @"\A[A-Za-z0-9][A-Za-z0-9._-]{0,127}\z"))
                throw new InvalidOperationException("Plugin ID and version must contain only letters, digits, dots, underscores or hyphens.");
            if (!Uri.TryCreate(entry.DownloadUrl, UriKind.Absolute, out var downloadUri)
                || downloadUri.Scheme != Uri.UriSchemeHttps || !string.IsNullOrEmpty(downloadUri.UserInfo))
                throw new InvalidOperationException("Plugin downloads require an HTTPS URL without embedded credentials.");
            var expectedHash = entry.Sha256;
            if (string.IsNullOrEmpty(expectedHash) || !Regex.IsMatch(expectedHash, @"\A[0-9a-fA-F]{64}\z"))
                throw new InvalidOperationException("A valid SHA-256 value is required to install a plugin.");

            var ext = Path.GetExtension(downloadUri.AbsolutePath);
            if (string.IsNullOrEmpty(ext)) ext = ".dll";
            if (!Regex.IsMatch(ext, @"\A\.[A-Za-z0-9]{1,16}\z"))
                throw new InvalidOperationException("The plugin download has an invalid file extension.");

            Directory.CreateDirectory(PluginsDir);
            var tmp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".plg");
            try
            {
                using (var stream = await _http.GetStreamAsync(entry.DownloadUrl))
                using (var fs = File.Create(tmp))
                    await stream.CopyToAsync(fs);

                using (var sha = SHA256.Create())
                using (var fs = File.OpenRead(tmp))
                {
                    var hash = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
                    if (!string.Equals(hash, expectedHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException($"SHA-256 mismatch. Expected {expectedHash}, got {hash}.");
                }

                var destFile = Path.Combine(PluginsDir, $"{entry.Id}_{entry.Version}{ext}");
                File.Copy(tmp, destFile, overwrite: true);
                return destFile;
            }
            finally
            {
                try { File.Delete(tmp); } catch { }
            }
        }
    }
}
