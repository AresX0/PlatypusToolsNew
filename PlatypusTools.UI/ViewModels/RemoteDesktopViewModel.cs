using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.WebSockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Identity.Client;
using PlatypusTools.UI.Services;
using PlatypusTools.UI.Services.RemoteServer;

namespace PlatypusTools.UI.ViewModels;

/// <summary>
/// ViewModel for the Remote Desktop CLIENT — connects to a remote PlatypusTools
/// instance over WebSocket and displays the remote screen with mouse/keyboard forwarding.
/// </summary>
public class RemoteDesktopViewModel : BindableBase
{
    #region Fields

    private string _hostAddress = "";
    private int _hostPort = 47392;
    private bool _useHttps = true;
    private string _authenticationMode = "Pairing code";
    private string _pairingCode = "";
    private bool _isConnected;
    private bool _isConnecting;
    private string _statusMessage = "Not connected";
    private string _connectionInfo = "";
    private int _fps;
    private int _jpegQuality = 50;
    private int _maxFps = 15;
    private int _selectedMonitorIndex = -1;
    private double _latencyMs;
    private long _bytesReceived;
    private long _framesReceived;
    private int _remoteScreenWidth;
    private int _remoteScreenHeight;
    private bool _isInputEnabled = true;
    private bool _isViewOnly;
    private ImageSource? _frameImage;

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _cts;
    private readonly object _frameLock = new();
    private static readonly CertificatePinService _pinService = new();

    #endregion

    #region Properties

    public string HostAddress
    {
        get => _hostAddress;
        set => SetProperty(ref _hostAddress, value);
    }

    public int HostPort
    {
        get => _hostPort;
        set => SetProperty(ref _hostPort, value);
    }

    public bool UseHttps
    {
        get => _useHttps;
        set => SetProperty(ref _useHttps, value);
    }

    public IReadOnlyList<string> AuthenticationModes { get; } =
        new[] { "Pairing code", "Entra ID", "Cloudflare Access", "None (legacy)" };

    public string AuthenticationMode
    {
        get => _authenticationMode;
        set
        {
            if (SetProperty(ref _authenticationMode, value))
                PairingCode = "";
        }
    }

    public string PairingCode
    {
        get => _pairingCode;
        set => SetProperty(ref _pairingCode, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        set
        {
            SetProperty(ref _isConnected, value);
            RaisePropertyChanged(nameof(CanConnect));
            RaisePropertyChanged(nameof(ConnectButtonText));
        }
    }

    public bool IsConnecting
    {
        get => _isConnecting;
        set
        {
            SetProperty(ref _isConnecting, value);
            RaisePropertyChanged(nameof(CanConnect));
            RaisePropertyChanged(nameof(ConnectButtonText));
        }
    }

    public bool CanConnect => !IsConnecting;

    public string ConnectButtonText => IsConnected ? "Disconnect" : IsConnecting ? "Connecting..." : "Connect";

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string ConnectionInfo
    {
        get => _connectionInfo;
        set => SetProperty(ref _connectionInfo, value);
    }

    public int Fps
    {
        get => _fps;
        set => SetProperty(ref _fps, value);
    }

    public int JpegQuality
    {
        get => _jpegQuality;
        set
        {
            if (SetProperty(ref _jpegQuality, Math.Clamp(value, 1, 100)))
                SendQualitySettingsAsync();
        }
    }

    public int MaxFps
    {
        get => _maxFps;
        set
        {
            if (SetProperty(ref _maxFps, Math.Clamp(value, 1, 60)))
                SendQualitySettingsAsync();
        }
    }

    public int SelectedMonitorIndex
    {
        get => _selectedMonitorIndex;
        set
        {
            if (SetProperty(ref _selectedMonitorIndex, value))
                SendQualitySettingsAsync();
        }
    }

    public double LatencyMs
    {
        get => _latencyMs;
        set => SetProperty(ref _latencyMs, value);
    }

    public long BytesReceived
    {
        get => _bytesReceived;
        set
        {
            SetProperty(ref _bytesReceived, value);
            RaisePropertyChanged(nameof(BytesReceivedDisplay));
        }
    }

    public string BytesReceivedDisplay => BytesReceived < 1_000_000
        ? $"{BytesReceived / 1024.0:F0} KB"
        : $"{BytesReceived / 1_048_576.0:F1} MB";

    public long FramesReceived
    {
        get => _framesReceived;
        set => SetProperty(ref _framesReceived, value);
    }

    public int RemoteScreenWidth
    {
        get => _remoteScreenWidth;
        set => SetProperty(ref _remoteScreenWidth, value);
    }

    public int RemoteScreenHeight
    {
        get => _remoteScreenHeight;
        set => SetProperty(ref _remoteScreenHeight, value);
    }

    public bool IsInputEnabled
    {
        get => _isInputEnabled;
        set => SetProperty(ref _isInputEnabled, value);
    }

    public bool IsViewOnly
    {
        get => _isViewOnly;
        set
        {
            SetProperty(ref _isViewOnly, value);
            IsInputEnabled = !value;
        }
    }

    /// <summary>
    /// The current frame image. Bound to the Image control in the view.
    /// </summary>
    public ImageSource? FrameImage
    {
        get => _frameImage;
        set => SetProperty(ref _frameImage, value);
    }

    public List<Services.RemoteDesktop.MonitorInfo> RemoteMonitors { get; } = new();

    #endregion

    #region Commands

    public ICommand ConnectCommand { get; }
    public ICommand ToggleViewOnlyCommand { get; }
    public ICommand SendCtrlAltDelCommand { get; }
    public ICommand FitToWindowCommand { get; }

    #endregion

    public RemoteDesktopViewModel()
    {
        ConnectCommand = new RelayCommand(_ => ToggleConnection());
        ToggleViewOnlyCommand = new RelayCommand(_ => IsViewOnly = !IsViewOnly);
        SendCtrlAltDelCommand = new RelayCommand(_ => SendSpecialKey("ctrl_alt_del"), _ => IsConnected);
        FitToWindowCommand = new RelayCommand(_ => { /* handled by view */ });

        // Load last-used connection settings
        LoadSettings();
    }

    #region Connection Management

    private async void ToggleConnection()
    {
        if (IsConnected)
        {
            await DisconnectAsync();
        }
        else
        {
            await ConnectAsync();
        }
    }

    public async Task ConnectAsync()
    {
        if (IsConnected || IsConnecting) return;

        IsConnecting = true;
        StatusMessage = "Connecting...";

        try
        {
            _cts = new CancellationTokenSource();
            _ws = new ClientWebSocket();
            var origin = RemoteDesktopAuthentication.CreateOrigin(HostAddress, HostPort, UseHttps);
            var scheme = UseHttps ? "wss" : "ws";
            var uri = new UriBuilder(origin) { Scheme = scheme, Path = "/ws/remote-desktop" }.Uri;
            var hostKey = $"{origin.Host}:{origin.Port}";
            if (UseHttps)
            {
                _ws.Options.RemoteCertificateValidationCallback = (sender, cert, chain, errors) =>
                    ValidateRemoteCertificate(hostKey, cert, errors);
            }

            _ws.Options.SetRequestHeader("Origin", origin.GetLeftPart(UriPartial.Authority));
            if (AuthenticationMode == "Pairing code" || AuthenticationMode == "Entra ID")
            {
                var cookies = new CookieContainer();
                using var handler = new HttpClientHandler
                {
                    CookieContainer = cookies,
                    AllowAutoRedirect = false,
                    ServerCertificateCustomValidationCallback = (request, cert, chain, errors) =>
                        ValidateRemoteCertificate(hostKey, cert, errors)
                };
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(30) };
                if (AuthenticationMode == "Pairing code")
                {
                    var code = PairingCode;
                    PairingCode = "";
                    await RemoteDesktopAuthentication.PairAsync(client, origin, code, _cts.Token);
                }
                else
                {
                    var config = await RemoteDesktopAuthentication.GetEntraConfigurationAsync(client, origin, _cts.Token);
                    StatusMessage = "Complete Entra ID sign-in in your browser...";
                    var identityClient = PublicClientApplicationBuilder.Create(config.ClientId)
                        .WithAuthority(config.Authority)
                        .WithRedirectUri("http://localhost")
                        .Build();
                    var result = await identityClient.AcquireTokenInteractive(config.Scopes)
                        .WithUseEmbeddedWebView(false)
                        .ExecuteAsync(_cts.Token);
                    await RemoteDesktopAuthentication.ExchangeEntraTokenAsync(client, origin, result.AccessToken, _cts.Token);
                }
                if (cookies.GetCookies(origin)[RemoteSessionManager.CookieName] == null)
                    throw new InvalidOperationException("The remote server did not issue an authentication session.");
                _ws.Options.Cookies = cookies;
            }
            else if (AuthenticationMode == "Cloudflare Access")
            {
                if (!UseHttps)
                    throw new InvalidOperationException("Cloudflare Access requires HTTPS.");
                StatusMessage = "Complete Cloudflare Access sign-in in your browser...";
                var token = await GetCloudflareTokenAsync(origin, _cts.Token);
                _ws.Options.SetRequestHeader("cf-access-token", token);
                _ws.Options.SetRequestHeader("Cf-Access-Jwt-Assertion", token);
            }
            else if (AuthenticationMode != "None (legacy)")
            {
                throw new InvalidOperationException("Select a supported authentication method.");
            }

            await _ws.ConnectAsync(uri, _cts.Token);

            IsConnected = true;
            IsConnecting = false;
            StatusMessage = $"Connected to {HostAddress}:{HostPort}";
            ConnectionInfo = $"{scheme}://{HostAddress}:{HostPort}";

            // Save settings for next time
            SaveSettings();

            // Start receiving frames
            var cancellationToken = _cts.Token;
            _ = Task.Run(() => ReceiveLoopAsync(cancellationToken));
        }
        catch (Exception ex)
        {
            IsConnecting = false;
            await DisconnectAsync();
            StatusMessage = $"Connection failed: {ex.Message}";
            Debug.WriteLine($"[RemoteDesktop Client] Connect error: {ex.GetType().Name}");
        }
    }

    private static bool ValidateRemoteCertificate(string hostKey, X509Certificate? cert, SslPolicyErrors errors)
    {
        if (cert == null) return false;
        if (errors == SslPolicyErrors.None) return true;

        var pinned = _pinService.GetPin(hostKey);
        var current = CertificatePinService.ComputeThumbprint(cert);
        if (pinned == null)
        {
            var prompt =
                $"The remote server at {hostKey} is using a self-signed certificate.\n\n" +
                $"SHA-256 fingerprint:\n{FormatThumbprint(current)}\n\n" +
                "Verify this fingerprint matches the server you intend to connect to.\n\n" +
                "Trust this certificate for future connections?";
            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            var trust = dispatcher != null && dispatcher.Invoke(() =>
                MessageBox.Show(prompt, "Untrusted Remote Certificate", MessageBoxButton.YesNo, MessageBoxImage.Warning)
                == MessageBoxResult.Yes);
            if (trust) _pinService.Pin(hostKey, current);
            return trust;
        }

        if (!string.Equals(pinned, current, StringComparison.OrdinalIgnoreCase))
        {
            Debug.WriteLine($"[RemoteDesktop] CERT PIN MISMATCH for {hostKey}.");
            return false;
        }
        return true;
    }

    private static async Task<string> GetCloudflareTokenAsync(Uri origin, CancellationToken cancellationToken)
    {
        var executable = CloudflareTunnelService.ResolveCloudflaredPath();
        if (!File.Exists(executable))
            throw new InvalidOperationException("Install cloudflared from Settings > Dependencies to use Cloudflare Access.");

        var url = origin.GetLeftPart(UriPartial.Authority);
        var temporaryHome = Directory.CreateTempSubdirectory("PlatypusAccess-");
        try
        {
            await RunCloudflaredAsync(executable, ["access", "login", url], temporaryHome.FullName, cancellationToken);
            var token = (await RunCloudflaredAsync(executable, ["access", "token", $"-app={url}"],
                temporaryHome.FullName, cancellationToken)).Trim();
            if (token.Length is < 20 or > 16384 || token.Count(c => c == '.') != 2
                || token.Any(c => !char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_' && c != '.'))
                throw new InvalidOperationException("Cloudflare Access did not return a valid application token.");
            return token;
        }
        finally
        {
            try
            {
                temporaryHome.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new IOException($"Could not remove temporary Cloudflare credentials at {temporaryHome.FullName}. Remove that folder manually.", ex);
            }
        }
    }

    private static async Task<string> RunCloudflaredAsync(
        string executable, string[] arguments, string temporaryHome, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.Environment["HOME"] = temporaryHome;
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to start cloudflared.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errors = process.StandardError.ReadToEndAsync(cancellationToken);
        try
        {
            await process.WaitForExitAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            throw;
        }
        await errors;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Cloudflare Access sign-in failed (exit code {process.ExitCode}).");
        return await output;
    }

    private static string FormatThumbprint(string hex)
    {
        // Pretty-print "AABBCC..." as "AA:BB:CC:..."
        if (string.IsNullOrEmpty(hex)) return string.Empty;
        var sb = new StringBuilder(hex.Length + hex.Length / 2);
        for (int i = 0; i < hex.Length; i += 2)
        {
            if (i > 0) sb.Append(':');
            sb.Append(hex, i, Math.Min(2, hex.Length - i));
        }
        return sb.ToString();
    }

    public async Task DisconnectAsync()
    {
        _cts?.Cancel();

        if (_ws != null)
        {
            try
            {
                if (_ws.State == WebSocketState.Open)
                {
                    await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "User disconnect",
                        CancellationToken.None);
                }
            }
            catch { }
            finally
            {
                _ws.Dispose();
                _ws = null;
            }
        }

        IsConnected = false;
        IsConnecting = false;
        StatusMessage = "Disconnected";
        ConnectionInfo = "";
        Fps = 0;
        FrameImage = null;
        _cts?.Dispose();
        _cts = null;
    }

    #endregion

    #region Frame Receiving

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[4 * 1024 * 1024]; // 4 MB buffer for large frames
        var fpsCounter = 0;
        var fpsTimer = Stopwatch.StartNew();

        while (!ct.IsCancellationRequested && _ws?.State == WebSocketState.Open)
        {
            try
            {
                var result = await _ws.ReceiveAsync(new ArraySegment<byte>(buffer), ct);

                if (result.MessageType == WebSocketMessageType.Close)
                {
                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        StatusMessage = "Remote host closed connection";
                        IsConnected = false;
                    });
                    break;
                }

                if (result.MessageType == WebSocketMessageType.Binary)
                {
                    // Binary = JPEG frame
                    var frameData = new byte[result.Count];
                    Buffer.BlockCopy(buffer, 0, frameData, 0, result.Count);
                    
                    BytesReceived += result.Count;
                    FramesReceived++;
                    fpsCounter++;

                    // Update FPS every second
                    if (fpsTimer.ElapsedMilliseconds >= 1000)
                    {
                        var currentFps = fpsCounter;
                        fpsCounter = 0;
                        fpsTimer.Restart();

                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            Fps = currentFps;
                        });
                    }

                    // Decode JPEG and update the frame on UI thread
                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        try
                        {
                            using var ms = new MemoryStream(frameData);
                            var decoder = new JpegBitmapDecoder(ms, BitmapCreateOptions.None,
                                BitmapCacheOption.OnLoad);
                            var frame = decoder.Frames[0];

                            // Freeze the frame so it can be used across threads
                            if (frame.CanFreeze) frame.Freeze();
                            FrameImage = frame;
                        }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"[RemoteDesktop Client] Frame decode error: {ex.Message}");
                        }
                    });
                }
                else if (result.MessageType == WebSocketMessageType.Text)
                {
                    // JSON metadata message
                    var json = Encoding.UTF8.GetString(buffer, 0, result.Count);
                    ProcessServerMessage(json);
                }
            }
            catch (OperationCanceledException) { break; }
            catch (WebSocketException wex)
            {
                Application.Current?.Dispatcher.Invoke(() =>
                {
                    StatusMessage = $"Connection lost: {wex.Message}";
                    IsConnected = false;
                });
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"[RemoteDesktop Client] Receive error: {ex.Message}");
            }
        }
    }

    private void ProcessServerMessage(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var type = doc.RootElement.GetProperty("type").GetString();

            switch (type)
            {
                case "screen_info":
                    var width = doc.RootElement.GetProperty("width").GetInt32();
                    var height = doc.RootElement.GetProperty("height").GetInt32();

                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        RemoteScreenWidth = width;
                        RemoteScreenHeight = height;
                        StatusMessage = $"Connected — {width}×{height}";
                    });

                    // Parse monitors
                    if (doc.RootElement.TryGetProperty("monitors", out var monitorsElement))
                    {
                        Application.Current?.Dispatcher.Invoke(() =>
                        {
                            RemoteMonitors.Clear();
                            foreach (var m in monitorsElement.EnumerateArray())
                            {
                                RemoteMonitors.Add(new Services.RemoteDesktop.MonitorInfo
                                {
                                    Index = m.GetProperty("index").GetInt32(),
                                    Name = m.GetProperty("name").GetString() ?? "",
                                    Width = m.GetProperty("width").GetInt32(),
                                    Height = m.GetProperty("height").GetInt32(),
                                    IsPrimary = m.GetProperty("isPrimary").GetBoolean()
                                });
                            }
                            RaisePropertyChanged(nameof(RemoteMonitors));
                        });
                    }
                    break;

                case "error":
                    var errorMsg = doc.RootElement.GetProperty("message").GetString() ?? "Unknown error";
                    Application.Current?.Dispatcher.Invoke(() =>
                    {
                        StatusMessage = $"Host error: {errorMsg}";
                    });
                    break;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[RemoteDesktop Client] Message parse error: {ex.Message}");
        }
    }

    #endregion

    #region Input Sending

    /// <summary>
    /// Sends a mouse move event with normalized coordinates (0–1).
    /// Called from the view's mouse handler.
    /// </summary>
    public async void SendMouseMove(double normalizedX, double normalizedY)
    {
        if (!IsConnected || !IsInputEnabled || _ws == null) return;

        var json = JsonSerializer.Serialize(new { type = "mouse_move", x = normalizedX, y = normalizedY });
        await SendTextAsync(json);
    }

    /// <summary>
    /// Sends a mouse button event.
    /// </summary>
    public async void SendMouseButton(double normalizedX, double normalizedY, string button, bool isDown)
    {
        if (!IsConnected || !IsInputEnabled || _ws == null) return;

        var type = isDown ? "mouse_down" : "mouse_up";
        var json = JsonSerializer.Serialize(new { type, x = normalizedX, y = normalizedY, button });
        await SendTextAsync(json);
    }

    /// <summary>
    /// Sends a mouse scroll event.
    /// </summary>
    public async void SendMouseScroll(double normalizedX, double normalizedY, int delta)
    {
        if (!IsConnected || !IsInputEnabled || _ws == null) return;

        var json = JsonSerializer.Serialize(new { type = "mouse_scroll", x = normalizedX, y = normalizedY, delta });
        await SendTextAsync(json);
    }

    /// <summary>
    /// Sends a key down/up event.
    /// </summary>
    public async void SendKeyEvent(int virtualKeyCode, bool isDown)
    {
        if (!IsConnected || !IsInputEnabled || _ws == null) return;

        var type = isDown ? "key_down" : "key_up";
        var json = JsonSerializer.Serialize(new { type, keyCode = virtualKeyCode });
        await SendTextAsync(json);
    }

    /// <summary>
    /// Sends a special key sequence (like Ctrl+Alt+Del).
    /// </summary>
    public async void SendSpecialKey(string key)
    {
        if (!IsConnected || _ws == null) return;

        var json = JsonSerializer.Serialize(new { type = key });
        await SendTextAsync(json);
    }

    private async void SendQualitySettingsAsync()
    {
        if (!IsConnected || _ws == null) return;

        var json = JsonSerializer.Serialize(new
        {
            type = "quality",
            jpegQuality = JpegQuality,
            maxFps = MaxFps,
            monitorIndex = SelectedMonitorIndex
        });
        await SendTextAsync(json);
    }

    private async Task SendTextAsync(string json)
    {
        if (_ws?.State != WebSocketState.Open) return;

        try
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            await _ws.SendAsync(new ArraySegment<byte>(bytes), WebSocketMessageType.Text, true,
                _cts?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[RemoteDesktop Client] Send error: {ex.Message}");
        }
    }

    #endregion

    #region Settings Persistence

    private void LoadSettings()
    {
        try
        {
            var settings = SettingsManager.Current;
            HostAddress = settings.RemoteDesktopHost ?? "";
            HostPort = settings.RemoteDesktopPort > 0 ? settings.RemoteDesktopPort : 47392;
            UseHttps = settings.RemoteDesktopUseHttps;
            JpegQuality = settings.RemoteDesktopQuality > 0 ? settings.RemoteDesktopQuality : 50;
            MaxFps = settings.RemoteDesktopMaxFps > 0 ? settings.RemoteDesktopMaxFps : 15;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[RemoteDesktop Client] LoadSettings error: {ex.Message}");
        }
    }

    private void SaveSettings()
    {
        try
        {
            var settings = SettingsManager.Current;
            settings.RemoteDesktopHost = HostAddress;
            settings.RemoteDesktopPort = HostPort;
            settings.RemoteDesktopUseHttps = UseHttps;
            settings.RemoteDesktopQuality = JpegQuality;
            settings.RemoteDesktopMaxFps = MaxFps;
            SettingsManager.SaveCurrent();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[RemoteDesktop Client] SaveSettings error: {ex.Message}");
        }
    }

    #endregion
}
