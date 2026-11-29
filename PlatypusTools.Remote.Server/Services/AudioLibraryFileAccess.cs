using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;
using PlatypusTools.Core.Models.Remote;

namespace PlatypusTools.Remote.Server.Services;

internal static class AudioLibraryFileAccess
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp3", ".wav", ".flac", ".ogg", ".m4a", ".aac", ".wma", ".opus"
    };

    public static async Task<(FileStream Stream, string ContentType)?> TryOpenAsync(
        string? requestedPath,
        IRemoteAudioService audioService,
        ILogger logger)
    {
        if (string.IsNullOrWhiteSpace(requestedPath) || IsDevicePath(requestedPath))
        {
            logger.LogWarning("Rejected audio stream request with an empty or device path.");
            return null;
        }

        IReadOnlyList<LibraryFolderDto> folders;
        try
        {
            folders = await audioService.GetLibraryFoldersAsync();
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Unable to retrieve configured audio library roots.");
            return null;
        }

        if (folders is null)
        {
            logger.LogError("Audio service returned a null configured library-root list.");
            return null;
        }

        foreach (var folder in folders)
        {
            if (folder is null)
            {
                logger.LogWarning("Ignoring a null configured audio library root.");
                continue;
            }

            if (!TryResolveCandidate(requestedPath, folder.Path, logger, out var root, out var candidate))
                continue;

            if (!IsWithin(root, candidate))
            {
                logger.LogWarning("Rejected audio stream path outside its configured library root: {Path}", requestedPath);
                continue;
            }

            if (!AllowedExtensions.Contains(Path.GetExtension(candidate)))
            {
                logger.LogWarning("Rejected audio stream path with unsupported media type: {Path}", requestedPath);
                continue;
            }

            if (!HasNoReparsePoints(root, logger) || !HasNoReparsePoints(candidate, logger))
            {
                logger.LogWarning("Rejected audio stream path containing a link or reparse point: {Path}", requestedPath);
                continue;
            }

            FileStream stream;
            try
            {
                stream = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.Read);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Unable to open requested audio stream path: {Path}", requestedPath);
                continue;
            }

            if (TryGetFinalPath(stream.SafeFileHandle, logger, out var finalPath) &&
                PathsEqual(candidate, finalPath) &&
                IsWithin(root, finalPath) &&
                AllowedExtensions.Contains(Path.GetExtension(finalPath)))
            {
                return (stream, GetContentType(finalPath));
            }

            await stream.DisposeAsync();
            logger.LogWarning("Rejected audio stream after opening because its resolved path is a link/alias, outside the configured library, or unsupported: {Path}", requestedPath);
        }

        logger.LogWarning("Audio stream request did not match an accessible configured library file: {Path}", requestedPath);
        return null;
    }

    private static bool TryResolveCandidate(
        string requestedPath,
        string configuredRoot,
        ILogger logger,
        out string root,
        out string candidate)
    {
        root = string.Empty;
        candidate = string.Empty;

        try
        {
            if (string.IsNullOrWhiteSpace(configuredRoot) || IsDevicePath(configuredRoot))
            {
                logger.LogWarning("Ignoring empty or device-path audio library root.");
                return false;
            }

            // Explicit UNC roots are supported. Mapped drives or aliases resolving to a different final path fail closed.
            root = Path.GetFullPath(configuredRoot);
            if (!Path.IsPathFullyQualified(root) || IsDevicePath(root))
            {
                logger.LogWarning("Ignoring invalid configured audio library root: {Root}", configuredRoot);
                return false;
            }

            var combined = Path.IsPathFullyQualified(requestedPath)
                ? requestedPath
                : Path.Combine(root, requestedPath);
            if (IsDevicePath(combined))
            {
                logger.LogWarning("Rejected audio stream device path: {Path}", requestedPath);
                return false;
            }

            candidate = Path.GetFullPath(combined);
            if (!Path.IsPathFullyQualified(candidate) || IsDevicePath(candidate))
            {
                logger.LogWarning("Rejected non-absolute or device audio stream path: {Path}", requestedPath);
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Rejected invalid audio stream or library path: {Path}", requestedPath);
            return false;
        }
    }

    private static bool IsWithin(string root, string candidate)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var normalizedRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var normalizedCandidate = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));

        if (string.Equals(normalizedRoot, normalizedCandidate, comparison))
            return false;

        var rootPrefix = Path.EndsInDirectorySeparator(normalizedRoot)
            ? normalizedRoot
            : normalizedRoot + Path.DirectorySeparatorChar;
        return normalizedCandidate.StartsWith(rootPrefix, comparison);
    }

    private static bool PathsEqual(string first, string second)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            comparison);
    }

    private static bool HasNoReparsePoints(string path, ILogger logger)
    {
        try
        {
            var fullPath = Path.GetFullPath(path);
            var root = Path.GetPathRoot(fullPath);
            if (string.IsNullOrEmpty(root))
                return false;

            var current = root;
            var attributes = File.GetAttributes(current);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
                return false;

            var relative = Path.GetRelativePath(root, fullPath);
            foreach (var component in relative.Split(
                         new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar },
                         StringSplitOptions.RemoveEmptyEntries))
            {
                current = Path.Combine(current, component);
                attributes = File.GetAttributes(current);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unable to verify audio library path for links or reparse points: {Path}", path);
            return false;
        }
    }

    private static bool IsDevicePath(string path) =>
        path.StartsWith(@"\\?\", StringComparison.Ordinal) ||
        path.StartsWith(@"\\.\", StringComparison.Ordinal);

    private static bool TryGetFinalPath(SafeFileHandle handle, ILogger logger, out string finalPath)
    {
        finalPath = string.Empty;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                var buffer = new StringBuilder(32768);
                var length = GetFinalPathNameByHandle(handle, buffer, (uint)buffer.Capacity, 0);
                if (length == 0 || length >= buffer.Capacity)
                    return false;

                finalPath = buffer.ToString();
                if (finalPath.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                    finalPath = @"\\" + finalPath[8..];
                else if (finalPath.StartsWith(@"\\?\", StringComparison.Ordinal))
                    finalPath = finalPath[4..];
                return Path.IsPathFullyQualified(finalPath);
            }

            if (OperatingSystem.IsLinux())
            {
                var descriptorPath = $"/proc/self/fd/{handle.DangerousGetHandle()}";
                var target = new FileInfo(descriptorPath).ResolveLinkTarget(returnFinalTarget: true);
                if (target is null)
                    return false;
                finalPath = Path.GetFullPath(target.FullName);
                return Path.IsPathFullyQualified(finalPath);
            }

            logger.LogWarning("Audio streaming path verification is unsupported on this operating system.");
            return false;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Unable to verify the resolved audio stream path.");
            return false;
        }
    }

    private static string GetContentType(string path) =>
        Path.GetExtension(path).ToLowerInvariant() switch
        {
            ".mp3" => "audio/mpeg",
            ".wav" => "audio/wav",
            ".flac" => "audio/flac",
            ".ogg" => "audio/ogg",
            ".m4a" => "audio/mp4",
            ".aac" => "audio/aac",
            ".wma" => "audio/x-ms-wma",
            ".opus" => "audio/opus",
            _ => throw new InvalidOperationException("Unsupported audio type.")
        };

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandle(
        SafeFileHandle hFile,
        StringBuilder lpszFilePath,
        uint cchFilePath,
        uint dwFlags);
}
