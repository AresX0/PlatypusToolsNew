using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace PlatypusTools.UI.Services.RemoteServer;

internal static class RemoteLibraryPathPolicy
{
    private static readonly HashSet<string> MediaExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".flac", ".wav", ".ogg", ".m4a", ".aac", ".wma",
        ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm",
        ".mpeg", ".mpg", ".m4v", ".3gp", ".ts", ".m2ts"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".gif", ".tiff", ".webp", ".ico"
    };

    public static bool IsMediaFile(string path) => MediaExtensions.Contains(Path.GetExtension(path));
    public static bool IsImageFile(string path) => ImageExtensions.Contains(Path.GetExtension(path));

    public static bool IsWithinRoots(string path, IEnumerable<string> roots)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path))
            return false;

        try
        {
            var fullPath = Path.GetFullPath(path);
            if (OperatingSystem.IsWindows() && fullPath.IndexOf(':', 2) >= 0)
                return false;

            var comparison = OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            var contained = roots.Where(root => !string.IsNullOrWhiteSpace(root) && Path.IsPathFullyQualified(root))
                .Select(Path.GetFullPath)
                .Any(root =>
                {
                    var normalizedRoot = Path.TrimEndingDirectorySeparator(root);
                    var prefix = Path.EndsInDirectorySeparator(normalizedRoot)
                        ? normalizedRoot : normalizedRoot + Path.DirectorySeparatorChar;
                    return string.Equals(fullPath, normalizedRoot, comparison)
                        || fullPath.StartsWith(prefix, comparison);
                });
            if (!contained)
                return false;

            var current = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(current))
                return false;
            foreach (var component in fullPath[current.Length..].Split(
                new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, component);
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return false;
            }
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            Debug.WriteLine($"[Remote] Unable to authorize library path: {ex.Message}");
            return false;
        }
    }

    public static async Task<IReadOnlyList<string>> GetAudioFoldersAsync()
    {
        var path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "PlatypusTools", "enhanced_library_folders.json");
        if (!File.Exists(path))
            return Array.Empty<string>();

        try
        {
            await using var stream = File.OpenRead(path);
            return await JsonSerializer.DeserializeAsync<List<string>>(stream) ?? new List<string>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            Debug.WriteLine($"[Remote] Unable to load audio library folders: {ex.Message}");
            return Array.Empty<string>();
        }
    }
}
