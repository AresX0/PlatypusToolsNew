using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.NetworkInformation;
using System.Threading.Tasks;

namespace PlatypusTools.Core.Services
{
    public class DependencyCheckerService
    {
        public async Task<DependencyCheckResult> CheckAllDependenciesAsync()
        {
            var result = new DependencyCheckResult();

            result.FFmpegInstalled = await CheckFFmpegAsync();
            result.ExifToolInstalled = await CheckExifToolAsync();
            result.YtDlpInstalled = await CheckYtDlpAsync();
            result.WebView2Installed = CheckWebView2();
            result.TailscaleInstalled = CheckTailscale();
            result.CloudflaredInstalled = CheckCloudflared();
            result.PowerShellInstalled = await CheckPowerShellAsync();
            result.PythonInstalled = await CheckPythonAsync();
            result.YaraInstalled = await CheckYaraAsync();
            result.DockerInstalled = await CheckDockerAsync();

            result.AllDependenciesMet = result.FFmpegInstalled && result.ExifToolInstalled 
                && result.YtDlpInstalled && result.WebView2Installed;
            // Note: Tailscale and cloudflared are optional remote access tools, not required for AllDependenciesMet

            return result;
        }

        private async Task<bool> CheckFFmpegAsync()
        {
            try
            {
                // Check common installation paths
                var paths = new[]
                {
                    "ffmpeg",
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "ffmpeg.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ffmpeg", "bin", "ffmpeg.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "ffmpeg", "bin", "ffmpeg.exe"),
                    FFmpegService.BundledToolPath("ffmpeg.exe")
                };

                foreach (var path in paths)
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = path,
                            Arguments = "-version",
                            RedirectStandardOutput = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        using var process = Process.Start(psi);
                        if (process != null)
                        {
                            await process.WaitForExitAsync();
                            if (process.ExitCode == 0)
                            {
                                return true;
                            }
                        }
                    }
                    catch { }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private async Task<bool> CheckExifToolAsync()
        {
            try
            {
                var paths = new[]
                {
                    "exiftool",
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "exiftool.exe"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "exiftool", "exiftool.exe"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "exiftool_files", "exiftool.exe"),
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "exiftool-13.45_64", "exiftool.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PlatypusTools", "Tools", "exiftool.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PlatypusTools", "Tools", "exiftool", "exiftool.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "PlatypusTools", "Tools", "exiftool-13.45_64", "exiftool.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "exiftool", "exiftool.exe")
                };

                foreach (var path in paths)
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = path,
                            Arguments = "-ver",
                            RedirectStandardOutput = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        using var process = Process.Start(psi);
                        if (process != null)
                        {
                            await process.WaitForExitAsync();
                            if (process.ExitCode == 0)
                            {
                                return true;
                            }
                        }
                    }
                    catch { }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        private bool CheckWebView2()
        {
            try
            {
                // Check if WebView2 Runtime is installed
                var regKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}");
                if (regKey != null)
                {
                    regKey.Close();
                    return true;
                }

                regKey = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}");
                if (regKey != null)
                {
                    regKey.Close();
                    return true;
                }

                return false;
            }
            catch
            {
                // Assume it's installed if we can't check
                return true;
            }
        }

        private async Task<bool> CheckYtDlpAsync()
        {
            try
            {
                var paths = new[]
                {
                    "yt-dlp",
                    Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "yt-dlp.exe")
                };

                foreach (var path in paths)
                {
                    try
                    {
                        var psi = new ProcessStartInfo
                        {
                            FileName = path,
                            Arguments = "--version",
                            RedirectStandardOutput = true,
                            UseShellExecute = false,
                            CreateNoWindow = true
                        };

                        using var process = Process.Start(psi);
                        if (process != null)
                        {
                            await process.WaitForExitAsync();
                            if (process.ExitCode == 0)
                            {
                                return true;
                            }
                        }
                    }
                    catch { }
                }

                return false;
            }
            catch
            {
                return false;
            }
        }

        public string GetFFmpegDownloadUrl() => "https://ffmpeg.org/download.html";
        public string GetYaraDownloadUrl() => "https://github.com/VirusTotal/yara/releases";

        private async Task<bool> CheckYaraAsync()
        {
            var paths = new[]
            {
                "yara", "yara64",
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "yara64.exe"),
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "yara.exe"),
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "yara", "yara64.exe")
            };
            foreach (var p in paths)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = p,
                        Arguments = "--version",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var proc = Process.Start(psi);
                    if (proc != null)
                    {
                        await proc.WaitForExitAsync();
                        if (proc.ExitCode == 0) return true;
                    }
                }
                catch { }
            }
            return false;
        }
        public string GetExifToolDownloadUrl() => "https://exiftool.org/";
        public string GetYtDlpDownloadUrl() => "https://github.com/yt-dlp/yt-dlp/releases";
        public string GetWebView2DownloadUrl() => "https://developer.microsoft.com/en-us/microsoft-edge/webview2/";
        public string GetTailscaleDownloadUrl() => "https://tailscale.com/download/windows";
        public string GetCloudflaredDownloadUrl() => "https://github.com/cloudflare/cloudflared/releases";
        public string GetDockerDownloadUrl() => "https://www.docker.com/products/docker-desktop/";

        public static IEnumerable<string> GetDockerExecutableCandidates()
        {
            var candidates = new List<string>();
            foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? string.Empty)
                         .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    candidates.Add(Path.Combine(directory.Trim('"'), "docker.exe"));
                }
                catch (ArgumentException ex)
                {
                    Debug.WriteLine($"Skipping invalid PATH entry: {ex.Message}");
                }
            }
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Docker", "Docker", "resources", "bin", "docker.exe"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs", "DockerDesktop", "resources", "bin", "docker.exe"));
            return candidates.Where(File.Exists).Distinct(StringComparer.OrdinalIgnoreCase);
        }

        public async Task<bool> CheckDockerAsync()
        {
            foreach (var executable in GetDockerExecutableCandidates())
            {
                try
                {
                    var start = new ProcessStartInfo
                    {
                        FileName = executable,
                        UseShellExecute = false,
                        CreateNoWindow = true,
                        RedirectStandardOutput = true,
                        RedirectStandardError = true
                    };
                    start.ArgumentList.Add("compose");
                    start.ArgumentList.Add("version");
                    using var process = Process.Start(start);
                    if (process == null) continue;
                    var stdout = process.StandardOutput.ReadToEndAsync();
                    var stderr = process.StandardError.ReadToEndAsync();
                    using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromSeconds(10));
                    try
                    {
                        await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                    {
                        if (!process.HasExited) process.Kill(entireProcessTree: true);
                        Debug.WriteLine("Docker Compose version check timed out.");
                        continue;
                    }
                    await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                    if (process.ExitCode == 0) return true;
                    Debug.WriteLine($"Docker Compose check failed: {await stderr}");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException
                    or InvalidOperationException or System.ComponentModel.Win32Exception)
                {
                    Debug.WriteLine($"Docker dependency check failed: {ex.Message}");
                }
            }
            return false;
        }

        private bool CheckTailscale()
        {
            try
            {
                // Check common install paths
                var paths = new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Tailscale"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Tailscale")
                };

                if (paths.Any(Directory.Exists))
                    return true;

                // Also check if Tailscale network adapter exists
                try
                {
                    return NetworkInterface.GetAllNetworkInterfaces()
                        .Any(ni => ni.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase));
                }
                catch
                {
                    return false;
                }
            }
            catch
            {
                return false;
            }
        }

        private async Task<bool> CheckPowerShellAsync()
        {
            // Prefer pwsh, fallback to legacy powershell.exe (always present on Windows).
            foreach (var exe in new[] { "pwsh", "powershell" })
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = exe,
                        Arguments = "-NoProfile -Command $PSVersionTable.PSVersion.Major",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var process = Process.Start(psi);
                    if (process != null)
                    {
                        await process.WaitForExitAsync().ConfigureAwait(false);
                        if (process.ExitCode == 0) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private async Task<bool> CheckPythonAsync()
        {
            var paths = new[]
            {
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Tools", "python", "python.exe"),
                "python",
                "python3"
            };
            foreach (var p in paths)
            {
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = p,
                        Arguments = "--version",
                        RedirectStandardOutput = true,
                        RedirectStandardError = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var process = Process.Start(psi);
                    if (process != null)
                    {
                        await process.WaitForExitAsync().ConfigureAwait(false);
                        if (process.ExitCode == 0) return true;
                    }
                }
                catch { }
            }
            return false;
        }

        private bool CheckCloudflared()
        {
            try
            {
                // Check app data path (where PlatypusTools installs it)
                var appDataPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "PlatypusTools", "cloudflared", "cloudflared.exe");
                if (File.Exists(appDataPath))
                    return true;

                // Check common install paths
                var paths = new[]
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "cloudflared", "cloudflared.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "cloudflared", "cloudflared.exe"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "cloudflared", "cloudflared.exe")
                };

                if (paths.Any(File.Exists))
                    return true;

                // Check system PATH
                try
                {
                    var psi = new ProcessStartInfo
                    {
                        FileName = "cloudflared",
                        Arguments = "--version",
                        RedirectStandardOutput = true,
                        UseShellExecute = false,
                        CreateNoWindow = true
                    };
                    using var process = Process.Start(psi);
                    if (process != null)
                    {
                        process.WaitForExit(5000);
                        return process.ExitCode == 0;
                    }
                }
                catch { }

                return false;
            }
            catch
            {
                return false;
            }
        }
    }

    public class DependencyCheckResult
    {
        public bool FFmpegInstalled { get; set; }
        public bool ExifToolInstalled { get; set; }
        public bool YtDlpInstalled { get; set; }
        public bool WebView2Installed { get; set; }
        public bool TailscaleInstalled { get; set; }
        public bool CloudflaredInstalled { get; set; }
        public bool PowerShellInstalled { get; set; }
        public bool PythonInstalled { get; set; }
        public bool YaraInstalled { get; set; }
        public bool DockerInstalled { get; set; }
        public bool AllDependenciesMet { get; set; }

        public string GetMissingDependenciesMessage()
        {
            var missing = new System.Collections.Generic.List<string>();
            if (!FFmpegInstalled) missing.Add("FFmpeg (for video operations)");
            if (!ExifToolInstalled) missing.Add("ExifTool (for metadata editing)");
            if (!YtDlpInstalled) missing.Add("yt-dlp (for streaming audio)");
            if (!WebView2Installed) missing.Add("WebView2 Runtime (for help system)");
            if (!TailscaleInstalled) missing.Add("Tailscale (optional - for secure remote access)");
            if (!CloudflaredInstalled) missing.Add("cloudflared (optional - for Cloudflare tunnel remote access)");
            if (!PowerShellInstalled) missing.Add("PowerShell (optional - for Scripting Console)");
            if (!PythonInstalled) missing.Add("Python (optional - for Scripting Console)");
            if (!YaraInstalled) missing.Add("YARA (optional - for malware rule scanning)");
            if (!DockerInstalled) missing.Add("Docker Desktop with Compose (optional - for Secure Browser)");

            if (missing.Count == 0)
                return "All dependencies are installed.";

            return $"Missing dependencies:\n• {string.Join("\n• ", missing)}";
        }
    }
}
