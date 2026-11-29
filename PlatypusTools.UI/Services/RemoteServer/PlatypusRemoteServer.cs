using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Reflection;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Threading;
using System.Threading.RateLimiting;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PlatypusTools.Core.Utilities;

namespace PlatypusTools.UI.Services.RemoteServer;

/// <summary>
/// Embedded web server for Platypus Remote - enables remote audio control via web/PWA.
/// Hosts SignalR hub and REST API for real-time playback control.
/// </summary>
public class PlatypusRemoteServer : IDisposable
{
    private static PlatypusRemoteServer? _current;
    
    /// <summary>
    /// Gets the current active server instance (set when server is created in AudioLibraryView).
    /// </summary>
    public static PlatypusRemoteServer? Current
    {
        get => _current;
        set => _current = value;
    }

    private IHost? _host;
    private readonly int _port;
    private bool _isRunning;
    private readonly CancellationTokenSource _cts = new();
    private readonly SemaphoreSlim _vaultRequestLock = new(1, 1);
    private readonly RemoteSessionManager _sessions = new();
    private readonly EntraConfig? _configurationOverride;
    private readonly X509Certificate2? _certificateOverride;
    private readonly IAudioServiceBridge? _audioBridgeOverride;
    private readonly Func<WebSocket, CancellationToken, Task>? _webSocketHandlerOverride;
    private readonly EntraIdTokenValidator? _entraValidatorOverride;
    private readonly IPAddress _listenAddress = IPAddress.Any;
    private string? _vaultOwner;
    private bool _cloudflareConfigured;
    private bool _entraConfigured;

    /// <summary>
    /// IP allowlist for remote connections. When empty, all IPs are allowed.
    /// Supports individual IPs (192.168.1.100) and CIDR notation (192.168.1.0/24).
    /// Loopback (127.0.0.1, ::1) is always allowed.
    /// </summary>
    private readonly List<string> _ipAllowlist = new();
    private bool _ipAllowlistEnabled;

    public event EventHandler<string>? LogMessage;
    public event EventHandler<bool>? ServerStateChanged;
    public event EventHandler<RemoteClientInfo>? ClientConnected;
    public event EventHandler<string>? ClientDisconnected;

    public bool IsRunning => _isRunning;
    public int Port => _port;
    public string ServerUrl => $"https://localhost:{_port}";
    public bool DirectPairingAvailable => _isRunning && !_cloudflareConfigured && !_entraConfigured;

    internal static bool IsPublicStaticAsset(string path)
    {
        if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/hub/", StringComparison.OrdinalIgnoreCase))
            return false;
        return path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".js", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".css", StringComparison.OrdinalIgnoreCase);
    }

    internal static string? GetVaultIdentity(HttpContext context)
    {
        var provider = context.Items["AuthProvider"] as string;
        if (provider == "pairing")
            return context.Items["PairingIdentity"] as string;
        if (context.Items["CfClaims"] is not IDictionary<string, string?> claims)
            return null;

        if (provider == "entra-id"
            && claims.TryGetValue("tid", out var tenant) && !string.IsNullOrWhiteSpace(tenant))
        {
            claims.TryGetValue("oid", out var objectId);
            claims.TryGetValue("sub", out var subject);
            var user = string.IsNullOrWhiteSpace(objectId) ? subject : objectId;
            return string.IsNullOrWhiteSpace(user) ? null : $"entra:{tenant}:{user}";
        }

        if (provider == "cloudflare-zero-trust"
            && claims.TryGetValue("sub", out var cfSubject) && !string.IsNullOrWhiteSpace(cfSubject))
            return $"cloudflare:{cfSubject}";

        return null;
    }

    internal static bool IsAllowedWebSocketOrigin(HttpContext context)
        => IsAllowedBrowserOrigin(context, allowMissingOrigin: true);

    internal static bool IsAllowedBrowserOrigin(HttpContext context, bool allowMissingOrigin)
    {
        var origins = context.Request.Headers.Origin;
        if (origins.Count == 0)
            return allowMissingOrigin;
        if (origins.Count != 1 || !Uri.TryCreate(origins[0], UriKind.Absolute, out var origin))
            return false;

        var request = context.Request;
        var defaultPort = request.IsHttps ? 443 : 80;
        return (request.Scheme == "https" || request.Scheme == "http")
            && string.Equals(origin.Scheme, request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(origin.Host, request.Host.Host, StringComparison.OrdinalIgnoreCase)
            && origin.Port == (request.Host.Port ?? defaultPort)
            && origin.UserInfo.Length == 0
            && origin.AbsolutePath == "/"
            && origin.Query.Length == 0
            && origin.Fragment.Length == 0;
    }

    /// <summary>
    /// Gets or sets whether the IP allowlist is enabled.
    /// </summary>
    public bool IpAllowlistEnabled
    {
        get => _ipAllowlistEnabled;
        set => _ipAllowlistEnabled = value;
    }

    /// <summary>
    /// Gets the current IP allowlist entries.
    /// </summary>
    public IReadOnlyList<string> IpAllowlist => _ipAllowlist;

    public PlatypusRemoteServer(int port = 47392)
    {
        _port = port;
        LoadIpAllowlist();
    }

    internal PlatypusRemoteServer(int port, EntraConfig configuration,
        X509Certificate2 certificate, IAudioServiceBridge audioBridge,
        Func<WebSocket, CancellationToken, Task>? webSocketHandler = null,
        EntraIdTokenValidator? entraValidator = null)
    {
        _port = port;
        _configurationOverride = configuration;
        _certificateOverride = certificate;
        _audioBridgeOverride = audioBridge;
        _webSocketHandlerOverride = webSocketHandler;
        _entraValidatorOverride = entraValidator;
        _listenAddress = IPAddress.Loopback;
    }

    /// <summary>
    /// Adds an IP or CIDR range to the allowlist.
    /// </summary>
    public void AddToAllowlist(string ipOrCidr)
    {
        if (!string.IsNullOrWhiteSpace(ipOrCidr) && !_ipAllowlist.Contains(ipOrCidr, StringComparer.OrdinalIgnoreCase))
        {
            _ipAllowlist.Add(ipOrCidr.Trim());
            SaveIpAllowlist();
            Log($"Added to IP allowlist: {ipOrCidr}");
        }
    }

    /// <summary>
    /// Removes an IP or CIDR range from the allowlist.
    /// </summary>
    public void RemoveFromAllowlist(string ipOrCidr)
    {
        if (_ipAllowlist.Remove(ipOrCidr))
        {
            SaveIpAllowlist();
            Log($"Removed from IP allowlist: {ipOrCidr}");
        }
    }

    /// <summary>
    /// Clears all IP allowlist entries.
    /// </summary>
    public void ClearAllowlist()
    {
        _ipAllowlist.Clear();
        SaveIpAllowlist();
        Log("IP allowlist cleared");
    }

    /// <summary>
    /// Checks if a remote IP address is allowed.
    /// </summary>
    private bool IsIpAllowed(IPAddress? remoteIp)
    {
        if (!_ipAllowlistEnabled || _ipAllowlist.Count == 0)
            return true; // Allowlist disabled or empty = allow all

        if (remoteIp == null)
            return false;

        // Loopback is always allowed
        if (IPAddress.IsLoopback(remoteIp))
            return true;

        var remoteStr = remoteIp.ToString();

        foreach (var entry in _ipAllowlist)
        {
            // CIDR notation support (e.g., 192.168.1.0/24)
            if (entry.Contains('/'))
            {
                if (IsInCidrRange(remoteIp, entry))
                    return true;
            }
            else
            {
                // Exact IP match
                if (IPAddress.TryParse(entry, out var allowedIp) && allowedIp.Equals(remoteIp))
                    return true;
                // String match fallback
                if (string.Equals(entry, remoteStr, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Checks if an IP address is within a CIDR range.
    /// </summary>
    private static bool IsInCidrRange(IPAddress address, string cidr)
    {
        try
        {
            var parts = cidr.Split('/');
            if (parts.Length != 2 || !IPAddress.TryParse(parts[0], out var network) || !int.TryParse(parts[1], out var prefixLength))
                return false;

            var networkBytes = network.GetAddressBytes();
            var addressBytes = address.GetAddressBytes();

            if (networkBytes.Length != addressBytes.Length)
                return false;

            var totalBits = networkBytes.Length * 8;
            if (prefixLength > totalBits)
                return false;

            for (int i = 0; i < networkBytes.Length; i++)
            {
                if (prefixLength >= 8)
                {
                    if (networkBytes[i] != addressBytes[i])
                        return false;
                    prefixLength -= 8;
                }
                else if (prefixLength > 0)
                {
                    var mask = (byte)(0xFF << (8 - prefixLength));
                    if ((networkBytes[i] & mask) != (addressBytes[i] & mask))
                        return false;
                    prefixLength = 0;
                }
                // Remaining bits don't need to match
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    private void LoadIpAllowlist()
    {
        try
        {
            var configPath = Path.Combine(SettingsManager.DataDirectory, "remote_ip_allowlist.json");
            if (File.Exists(configPath))
            {
                var json = File.ReadAllText(configPath);
                var config = System.Text.Json.JsonSerializer.Deserialize<IpAllowlistConfig>(json);
                if (config != null)
                {
                    _ipAllowlistEnabled = config.Enabled;
                    _ipAllowlist.Clear();
                    _ipAllowlist.AddRange(config.AllowedIps ?? Array.Empty<string>());
                }
            }
        }
        catch { }
    }

    private void SaveIpAllowlist()
    {
        try
        {
            var folder = SettingsManager.DataDirectory;
            Directory.CreateDirectory(folder);
            var configPath = Path.Combine(folder, "remote_ip_allowlist.json");
            var config = new IpAllowlistConfig
            {
                Enabled = _ipAllowlistEnabled,
                AllowedIps = _ipAllowlist.ToArray()
            };
            File.WriteAllText(configPath, System.Text.Json.JsonSerializer.Serialize(config,
                new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    private class IpAllowlistConfig
    {
        public bool Enabled { get; set; }
        public string[] AllowedIps { get; set; } = Array.Empty<string>();
    }

    public async Task StartAsync()
    {
        if (_isRunning) return;

        try
        {
            Log($"Starting Platypus Remote Server on port {_port}...");
            var entraConfig = _configurationOverride ?? EntraConfigService.Instance.Load();
            _cloudflareConfigured = entraConfig.CloudflareZeroTrustEnabled;
            _entraConfigured = entraConfig.EntraIdAuthEnabled;
            if (_cloudflareConfigured && (string.IsNullOrWhiteSpace(entraConfig.CloudflareTeamDomain)
                || string.IsNullOrWhiteSpace(entraConfig.CloudflareAudience)))
                throw new InvalidOperationException("Cloudflare authentication is enabled but its team domain or audience is missing.");
            if (_entraConfigured && (string.IsNullOrWhiteSpace(entraConfig.ClientId)
                || entraConfig.ClientId == EntraConfigService.GenericClientId))
                throw new InvalidOperationException("Entra ID authentication is enabled but its client ID is missing.");

            _host = Host.CreateDefaultBuilder()
                .ConfigureWebHostDefaults(webBuilder =>
                {
                    webBuilder.UseKestrel(options =>
                    {
                        // Cap incoming request body to 8 MB to mitigate DoS via oversized JSON.
                        // Vault/auth endpoints expect at most a few KB; file uploads use streamed
                        // SignalR/WebSocket channels which bypass this limit.
                        options.Limits.MaxRequestBodySize = 8 * 1024 * 1024;

                        var cert = _certificateOverride ?? SelfSignedCertificateHelper.GetOrCreateCertificate();
                        options.Listen(_listenAddress, _port, listenOptions =>
                        {
                            listenOptions.UseHttps(cert);
                        });
                    });
                    webBuilder.ConfigureServices(services =>
                    {
                        services.AddRateLimiter(options =>
                        {
                            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
                            options.AddPolicy("vault-unlock", context =>
                                RateLimitPartition.GetFixedWindowLimiter(
                                    GetVaultIdentity(context)
                                        ?? context.Connection.RemoteIpAddress?.ToString()
                                        ?? "unknown",
                                    _ => new FixedWindowRateLimiterOptions
                                    {
                                        PermitLimit = 10,
                                        Window = TimeSpan.FromMinutes(1),
                                        QueueLimit = 0,
                                        AutoReplenishment = true
                                    }));
                            options.AddPolicy("remote-auth", context =>
                                RateLimitPartition.GetFixedWindowLimiter(
                                    context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                                    _ => new FixedWindowRateLimiterOptions
                                    {
                                        PermitLimit = 10,
                                        Window = TimeSpan.FromMinutes(1),
                                        QueueLimit = 0,
                                        AutoReplenishment = true
                                    }));
                            options.OnRejected = async (rejection, cancellationToken) =>
                            {
                                await rejection.HttpContext.Response.WriteAsJsonAsync(
                                    new { error = rejection.HttpContext.Request.Path.StartsWithSegments("/api/auth")
                                        ? "Too many authentication attempts. Try again later."
                                        : "Too many unlock attempts. Try again later." },
                                    cancellationToken: cancellationToken);
                            };
                        });
                        // Add SignalR
                        services.AddSignalR(options =>
                        {
                            options.EnableDetailedErrors = true;
                        });

                        // Add CORS for PWA access
                        services.AddCors(options =>
                        {
                            options.AddDefaultPolicy(policy =>
                            {
                                policy.AllowAnyOrigin()
                                      .AllowAnyMethod()
                                      .AllowAnyHeader();
                            });
                        });

                        // Register audio service bridge
                        services.AddSingleton<IAudioServiceBridge>(sp => _audioBridgeOverride
                            ?? new AudioServiceBridge(EnhancedAudioPlayerService.Instance, this));

                        // Register video service bridge
                        services.AddSingleton<IVideoServiceBridge>(sp => new VideoServiceBridge());

                        // Register vault service bridge
                        services.AddSingleton<IVaultServiceBridge>(sp => new VaultServiceBridge(
                            new Vault.EncryptedVaultService()
                        ));

                        // Register image browser bridge
                        services.AddSingleton<IImageBrowserBridge>(sp => new ImageBrowserBridge());

                        // Register Plex-like feature services
                        services.AddSingleton<PlatypusTools.Core.Services.PlaylistService>();
                        services.AddSingleton<PlatypusTools.Core.Services.PlaybackHistoryService>();
                        services.AddSingleton<PlatypusTools.Core.Services.SubtitleService>();
                        services.AddSingleton<PlatypusTools.Core.Services.ContentOrganizationService>();
                        services.AddSingleton<PlatypusTools.Core.Services.TranscodingService>();

                        // Register Cloudflare Zero Trust validator (opt-in, disabled by default)
                        services.AddSingleton(new CloudflareZeroTrustValidator(
                            entraConfig.CloudflareZeroTrustEnabled,
                            entraConfig.CloudflareTeamDomain,
                            entraConfig.CloudflareAudience,
                            entraConfig.CloudflareAllowedEmails
                        ));

                        // Register Entra ID token validator (opt-in, disabled by default)
                        services.AddSingleton(_entraValidatorOverride ?? new EntraIdTokenValidator(
                            entraConfig.EntraIdAuthEnabled,
                            entraConfig.ClientId,
                            entraConfig.TenantId,
                            entraConfig.ApiScopeId,
                            entraConfig.EntraIdAllowedEmails
                        ));
                    });
                    webBuilder.Configure(app =>
                    {
                        app.UseRouting();
                        app.UseCors();
                        app.UseWebSockets();

                        // IP Allowlist middleware - reject connections not in allowlist
                        app.Use(async (context, next) =>
                        {
                            var remoteIp = context.Connection.RemoteIpAddress;
                            if (!IsIpAllowed(remoteIp))
                            {
                                Log($"Blocked connection from {remoteIp} - not in IP allowlist");
                                context.Response.StatusCode = 403;
                                await context.Response.WriteAsync("Forbidden: IP not in allowlist");
                                return;
                            }
                            await next();
                        });

                        // Security headers
                        app.Use(async (context, next) =>
                        {
                            context.Response.Headers.Append("X-Content-Type-Options", "nosniff");
                            context.Response.Headers.Append("X-Frame-Options", "DENY");
                            await next();
                        });

                        app.Use(async (context, next) =>
                        {
                            var hasCookie = context.Request.Cookies.ContainsKey(RemoteSessionManager.CookieName)
                                || context.Request.Cookies.ContainsKey("CF_Authorization");
                            var unsafeMethod = !HttpMethods.IsGet(context.Request.Method)
                                && !HttpMethods.IsHead(context.Request.Method)
                                && !HttpMethods.IsOptions(context.Request.Method);
                            if ((context.WebSockets.IsWebSocketRequest || unsafeMethod)
                                && !IsAllowedBrowserOrigin(context, allowMissingOrigin: !hasCookie))
                            {
                                Log("Blocked remote request with an untrusted origin.");
                                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                                return;
                            }
                            await next();
                        });

                        app.Use(async (context, next) =>
                        {
                            var session = _sessions.Authenticate(
                                context.Request.Cookies[RemoteSessionManager.CookieName],
                                _cloudflareConfigured, _entraConfigured);
                            if (session == null)
                            {
                                await next();
                                return;
                            }

                            context.Items["AuthProvider"] = session.Provider;
                            context.Items["CfEmail"] = session.Email;
                            context.Items["CfClaims"] = session.Claims;
                            context.Items["PairingIdentity"] = session.Identity;
                            var originalCancellation = context.RequestAborted;
                            using var linked = CancellationTokenSource.CreateLinkedTokenSource(
                                originalCancellation, session.Cancellation);
                            context.RequestAborted = linked.Token;
                            try
                            {
                                await next();
                            }
                            finally
                            {
                                context.RequestAborted = originalCancellation;
                            }
                        });

                        // Cloudflare Zero Trust JWT validation middleware
                        app.Use(async (context, next) =>
                        {
                            var cfValidator = context.RequestServices.GetRequiredService<CloudflareZeroTrustValidator>();
                            if (cfValidator.IsEnabled)
                            {
                                var path = context.Request.Path.Value ?? "/";

                                // Allow health endpoint and static assets without auth
                                if (path == "/health" || path == "/manifest.json" || path == "/sw.js"
                                    || path == "/api/auth/pair"
                                    || IsPublicStaticAsset(path))
                                {
                                    await next();
                                    return;
                                }

                                // Extract the CF Access JWT from header or cookie
                                var cfJwt = context.Request.Headers["Cf-Access-Jwt-Assertion"].FirstOrDefault()
                                         ?? context.Request.Cookies["CF_Authorization"];

                                var result = await cfValidator.ValidateTokenAsync(cfJwt);

                                if (!result.IsAuthenticated)
                                {
                                    Log($"CF Zero Trust auth failed: {result.ErrorMessage} (IP: {context.Connection.RemoteIpAddress})");

                                    if (result.RequiresStepUp && result.RequiredAuthContext != null)
                                    {
                                        // Return 401 with claims challenge for step-up auth
                                        var claimsRequest = Convert.ToBase64String(
                                            System.Text.Encoding.UTF8.GetBytes(
                                                $"{{\"access_token\":{{\"acrs\":{{\"essential\":true,\"value\":\"{result.RequiredAuthContext}\"}}}}}}"));
                                        context.Response.Headers.Append("WWW-Authenticate",
                                            $"Bearer error=\"insufficient_claims\", claims=\"{claimsRequest}\"");
                                    }

                                    context.Response.StatusCode = 401;
                                    context.Response.ContentType = "application/json";
                                    await context.Response.WriteAsJsonAsync(new
                                    {
                                        error = "unauthorized",
                                        message = result.ErrorMessage,
                                        requiresStepUp = result.RequiresStepUp,
                                        requiredContext = result.RequiredAuthContext
                                    });
                                    return;
                                }

                                // Store authenticated email for downstream use
                                context.Items["CfEmail"] = result.Email;
                                context.Items["CfClaims"] = result.Claims;
                                context.Items["AuthProvider"] = "cloudflare-zero-trust";
                                Log($"CF Zero Trust: authenticated {result.Email}");
                            }
                            await next();
                        });

                        // Entra ID Bearer token validation middleware
                        app.Use(async (context, next) =>
                        {
                            var entraValidator = context.RequestServices.GetRequiredService<EntraIdTokenValidator>();
                            if (entraValidator.IsEnabled && !context.Items.ContainsKey("AuthProvider"))
                            {
                                var path = context.Request.Path.Value ?? "/";

                                // Allow health endpoint, static assets, and MSAL config without auth
                                if (path == "/health" || path == "/manifest.json" || path == "/sw.js"
                                    || path == "/api/auth/config" || path == "/api/auth/status"
                                    || path == "/api/auth/pair" || path == "/api/auth/entra-session"
                                    || path.StartsWith("/authentication/", StringComparison.OrdinalIgnoreCase)
                                    || IsPublicStaticAsset(path)
                                    || path == "/" || path == "/index.html")
                                {
                                    await next();
                                    return;
                                }

                                // Extract Bearer token from Authorization header
                                var authHeader = context.Request.Headers["Authorization"].FirstOrDefault();
                                string? bearerToken = null;
                                if (authHeader != null && authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
                                {
                                    bearerToken = authHeader.Substring(7);
                                }

                                var entraResult = await entraValidator.ValidateTokenAsync(bearerToken);

                                if (!entraResult.IsAuthenticated)
                                {
                                    Log($"Entra ID auth failed: {entraResult.ErrorMessage} (IP: {context.Connection.RemoteIpAddress})");

                                    if (entraResult.RequiresStepUp && entraResult.RequiredAuthContext != null)
                                    {
                                        var claimsRequest = Convert.ToBase64String(
                                            System.Text.Encoding.UTF8.GetBytes(
                                                $"{{\"access_token\":{{\"acrs\":{{\"essential\":true,\"value\":\"{entraResult.RequiredAuthContext}\"}}}}}}"));
                                        context.Response.Headers.Append("WWW-Authenticate",
                                            $"Bearer error=\"insufficient_claims\", claims=\"{claimsRequest}\"");
                                    }

                                    context.Response.StatusCode = 401;
                                    context.Response.ContentType = "application/json";
                                    await context.Response.WriteAsJsonAsync(new
                                    {
                                        error = "unauthorized",
                                        message = entraResult.ErrorMessage,
                                        provider = "entra-id",
                                        requiresStepUp = entraResult.RequiresStepUp,
                                        requiredContext = entraResult.RequiredAuthContext
                                    });
                                    return;
                                }

                                context.Items["CfEmail"] = entraResult.Email;
                                context.Items["CfClaims"] = entraResult.Claims;
                                context.Items["AuthProvider"] = "entra-id";
                                Log($"Entra ID: authenticated {entraResult.Email}");
                            }
                            await next();
                        });

                        // Mandatory auth gate: all non-public routes require an authenticated identity.
                        app.Use(async (context, next) =>
                        {
                            var path = context.Request.Path.Value ?? "/";

                            // Public routes needed for health checks and auth bootstrapping.
                            var isPublicPath = path == "/"
                                || path == "/index.html"
                                || path == "/health"
                                || path == "/manifest.json"
                                || path == "/sw.js"
                                || path == "/api/auth/config"
                                || path == "/api/auth/status"
                                || path == "/api/auth/pair"
                                || path == "/api/auth/entra-session"
                                || path.StartsWith("/authentication/", StringComparison.OrdinalIgnoreCase)
                                || IsPublicStaticAsset(path);

                            if (isPublicPath)
                            {
                                await next();
                                return;
                            }

                            if (!context.Items.ContainsKey("AuthProvider"))
                            {
                                var cfValidator = context.RequestServices.GetRequiredService<CloudflareZeroTrustValidator>();
                                var entraValidator = context.RequestServices.GetRequiredService<EntraIdTokenValidator>();
                                var configuredProviders = new List<string>();
                                if (cfValidator.IsEnabled) configuredProviders.Add("cloudflare-zero-trust");
                                if (entraValidator.IsEnabled) configuredProviders.Add("entra-id");

                                var providerSummary = configuredProviders.Count > 0
                                    ? string.Join(", ", configuredProviders)
                                    : "none";

                                Log($"Blocked unauthenticated request to {path} from {context.Connection.RemoteIpAddress}. Auth providers enabled: {providerSummary}");

                                context.Response.StatusCode = 401;
                                context.Response.ContentType = "application/json";
                                await context.Response.WriteAsJsonAsync(new
                                {
                                    error = "unauthorized",
                                    message = "Authentication required for this endpoint.",
                                    configuredProviders
                                });
                                return;
                            }

                            await next();
                        });

                        app.UseRateLimiter();

                        // Serialize vault operations so ownership cannot change during an operation.
                        app.Use(async (context, next) =>
                        {
                            if (!context.Request.Path.StartsWithSegments("/api/vault"))
                            {
                                await next();
                                return;
                            }

                            var identity = GetVaultIdentity(context);
                            if (identity == null)
                            {
                                Log("Blocked vault request without a stable authenticated identity.");
                                context.Response.StatusCode = 401;
                                await context.Response.WriteAsJsonAsync(new { error = "A stable authenticated identity is required for vault access." });
                                return;
                            }

                            await _vaultRequestLock.WaitAsync(context.RequestAborted);
                            try
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked && !vault.IsMfaPending)
                                    _vaultOwner = null;
                                if (_vaultOwner?.StartsWith("pairing:", StringComparison.Ordinal) == true
                                    && !_sessions.IsIdentityActive(_vaultOwner))
                                {
                                    vault.Lock();
                                    _vaultOwner = null;
                                }
                                if (_vaultOwner != null && !string.Equals(_vaultOwner, identity, StringComparison.Ordinal))
                                {
                                    Log("Blocked vault request from a different authenticated identity.");
                                    context.Response.StatusCode = 403;
                                    await context.Response.WriteAsJsonAsync(new { error = "The vault is unlocked by another identity." });
                                    return;
                                }
                                if (_vaultOwner == null && (vault.IsUnlocked || vault.IsMfaPending))
                                {
                                    vault.Lock();
                                }

                                try
                                {
                                    await next();
                                }
                                finally
                                {
                                    if (vault.IsUnlocked || vault.IsMfaPending)
                                        _vaultOwner ??= identity;
                                    else
                                        _vaultOwner = null;
                                }
                            }
                            finally
                            {
                                _vaultRequestLock.Release();
                            }
                        });

                        app.Use(async (context, next) =>
                        {
                            var path = (context.Request.Path.Value ?? "").TrimEnd('/');
                            var photoFile = path.Equals("/api/photos/thumbnail", StringComparison.OrdinalIgnoreCase)
                                || path.Equals("/api/photos/full", StringComparison.OrdinalIgnoreCase)
                                || path.Equals("/api/photos/info", StringComparison.OrdinalIgnoreCase);
                            var photoFolder = path.Equals("/api/photos", StringComparison.OrdinalIgnoreCase);
                            var mediaFile = path.Equals("/api/stream", StringComparison.OrdinalIgnoreCase)
                                || path.Equals("/api/video/thumbnail", StringComparison.OrdinalIgnoreCase)
                                || path.Equals("/api/subtitles/tracks", StringComparison.OrdinalIgnoreCase)
                                || path.Equals("/api/subtitles/content", StringComparison.OrdinalIgnoreCase)
                                || path.Equals("/api/transcode/check", StringComparison.OrdinalIgnoreCase)
                                || path.Equals("/api/transcode/stream", StringComparison.OrdinalIgnoreCase);

                            if (photoFile || photoFolder || mediaFile)
                            {
                                var requestedPath = context.Request.Query[photoFolder ? "folder" : "path"].ToString();
                                if (!string.IsNullOrEmpty(requestedPath))
                                {
                                    IEnumerable<string> roots;
                                    if (photoFile || photoFolder)
                                    {
                                        roots = await context.RequestServices.GetRequiredService<IImageBrowserBridge>().GetImageFoldersAsync();
                                    }
                                    else
                                    {
                                        var videoRoots = await context.RequestServices.GetRequiredService<IVideoServiceBridge>().GetVideoFoldersAsync();
                                        roots = videoRoots.Concat(await RemoteLibraryPathPolicy.GetAudioFoldersAsync());
                                    }
                                    if ((photoFile && !RemoteLibraryPathPolicy.IsImageFile(requestedPath))
                                        || (mediaFile && !RemoteLibraryPathPolicy.IsMediaFile(requestedPath))
                                        || !RemoteLibraryPathPolicy.IsWithinRoots(requestedPath, roots))
                                    {
                                        Log("Blocked remote access to a path outside the configured media libraries or through a link.");
                                        context.Response.StatusCode = 403;
                                        await context.Response.WriteAsJsonAsync(new { error = "Path is outside the configured media libraries or traverses a link." });
                                        return;
                                    }
                                }
                            }
                            await next();
                        });

                        // Serve embedded PWA static files
                        app.Use(async (context, next) =>
                        {
                            var path = context.Request.Path.Value ?? "/";
                            if (await ServeEmbeddedResourceAsync(context, path))
                                return;
                            await next();
                        });

                        // ── Remote Desktop WebSocket endpoint ──
                        app.Use(async (context, next) =>
                        {
                            if (context.Request.Path == "/ws/remote-desktop" && context.WebSockets.IsWebSocketRequest)
                            {
                                if (!IsAllowedWebSocketOrigin(context))
                                {
                                    Log("Blocked Remote Desktop WebSocket with an untrusted origin.");
                                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                                    return;
                                }
                                Log("Remote Desktop: client connecting...");
                                var ws = await context.WebSockets.AcceptWebSocketAsync();
                                var handler = _webSocketHandlerOverride ?? RemoteDesktop.RemoteDesktopWebSocketHandler.HandleSessionAsync;
                                await handler(ws, context.RequestAborted);
                                Log("Remote Desktop: client disconnected");
                                return;
                            }
                            await next();
                        });

                        app.UseEndpoints(endpoints =>
                        {
                            // Health check — enhanced (IDEA-019)
                            endpoints.MapGet("/health", async context =>
                            {
                                var tailscale = TailscaleHelper.GetStatus();
                                var process = System.Diagnostics.Process.GetCurrentProcess();
                                var uptime = DateTime.UtcNow - process.StartTime.ToUniversalTime();
                                var appVersion = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "unknown";
                                
                                // Audio status
                                IAudioServiceBridge? audioBridge = null;
                                object? audioStatus = null;
                                try
                                {
                                    audioBridge = context.RequestServices.GetService<IAudioServiceBridge>();
                                    if (audioBridge != null)
                                    {
                                        var np = await audioBridge.GetNowPlayingAsync();
                                        audioStatus = new { playing = np != null, title = np?.Title, artist = np?.Artist };
                                    }
                                }
                                catch { audioStatus = new { playing = false, title = (string?)null, artist = (string?)null }; }

                                await context.Response.WriteAsJsonAsync(new
                                {
                                    status = "healthy",
                                    timestamp = DateTime.UtcNow,
                                    version = appVersion,
                                    uptime = new
                                    {
                                        totalSeconds = (int)uptime.TotalSeconds,
                                        display = $"{(int)uptime.TotalHours}h {uptime.Minutes}m {uptime.Seconds}s"
                                    },
                                    memory = new
                                    {
                                        workingSetMB = process.WorkingSet64 / (1024 * 1024),
                                        peakWorkingSetMB = process.PeakWorkingSet64 / (1024 * 1024),
                                        gcTotalMemoryMB = GC.GetTotalMemory(false) / (1024 * 1024)
                                    },
                                    system = new
                                    {
                                        os = Environment.OSVersion.ToString(),
                                        processors = Environment.ProcessorCount,
                                        is64Bit = Environment.Is64BitProcess,
                                        dotnetVersion = Environment.Version.ToString()
                                    },
                                    server = new
                                    {
                                        port = _port,
                                        portableMode = SettingsManager.IsPortableMode
                                    },
                                    audio = audioStatus,
                                    tailscale = new
                                    {
                                        installed = tailscale.IsInstalled,
                                        connected = tailscale.IsConnected,
                                        ip = tailscale.TailscaleIp,
                                        remoteUrl = TailscaleHelper.GetRemoteUrl(_port)
                                    }
                                });
                            });

                            // Auth status endpoint — lets webapp check authentication state and get MSAL config
                            endpoints.MapGet("/api/auth/status", async context =>
                            {
                                var cfValidator = context.RequestServices.GetRequiredService<CloudflareZeroTrustValidator>();
                                var entraValidator = context.RequestServices.GetRequiredService<EntraIdTokenValidator>();
                                var isZeroTrustEnabled = cfValidator.IsEnabled;
                                var isEntraIdEnabled = entraValidator.IsEnabled;
                                var email = context.Items.ContainsKey("CfEmail") ? context.Items["CfEmail"]?.ToString() : null;
                                var provider = context.Items.ContainsKey("AuthProvider") ? context.Items["AuthProvider"]?.ToString() : "none";

                                await context.Response.WriteAsJsonAsync(new
                                {
                                    authenticated = context.Items.ContainsKey("AuthProvider"),
                                    email = email,
                                    zeroTrustEnabled = isZeroTrustEnabled,
                                    entraIdEnabled = isEntraIdEnabled,
                                    provider = provider
                                });
                            });

                            endpoints.MapPost("/api/auth/pair", async context =>
                            {
                                if (_cloudflareConfigured || _entraConfigured)
                                {
                                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                                    await context.Response.WriteAsJsonAsync(new { error = "Direct pairing is disabled while an identity provider is configured." });
                                    return;
                                }
                                if (!context.Request.IsHttps || !IsAllowedBrowserOrigin(context, allowMissingOrigin: false))
                                {
                                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                                    await context.Response.WriteAsJsonAsync(new { error = "Pairing requires HTTPS and a same-origin request." });
                                    return;
                                }
                                if (!context.Request.HasJsonContentType())
                                {
                                    context.Response.StatusCode = StatusCodes.Status415UnsupportedMediaType;
                                    await context.Response.WriteAsJsonAsync(new { error = "A JSON pairing request is required." });
                                    return;
                                }
                                var bodyLimit = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
                                if (bodyLimit?.IsReadOnly == false)
                                    bodyLimit.MaxRequestBodySize = 1024;

                                PairingRequest? request;
                                try
                                {
                                    request = await context.Request.ReadFromJsonAsync<PairingRequest>();
                                }
                                catch (JsonException)
                                {
                                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                                    await context.Response.WriteAsJsonAsync(new { error = "Invalid pairing request." });
                                    return;
                                }

                                IssuedRemoteSession? issued;
                                try
                                {
                                    issued = _sessions.ExchangePairingCode(request?.Code);
                                }
                                catch (InvalidOperationException ex)
                                {
                                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                                    await context.Response.WriteAsJsonAsync(new { error = ex.Message });
                                    return;
                                }
                                if (issued == null)
                                {
                                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                    await context.Response.WriteAsJsonAsync(new { error = "The pairing code is invalid or expired." });
                                    return;
                                }

                                SetSessionCookie(context, issued);
                                await context.Response.WriteAsJsonAsync(new { authenticated = true, expiresAt = issued.Session.ExpiresAt });
                            }).RequireRateLimiting("remote-auth");

                            endpoints.MapPost("/api/auth/entra-session", async context =>
                            {
                                if (_cloudflareConfigured || !_entraConfigured || !context.Request.IsHttps
                                    || !IsAllowedBrowserOrigin(context, allowMissingOrigin: false))
                                {
                                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                                    await context.Response.WriteAsJsonAsync(new { error = "Entra sessions require HTTPS, a same-origin request, and Entra ID authentication." });
                                    return;
                                }

                                var header = context.Request.Headers.Authorization.FirstOrDefault();
                                var token = header != null && header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)
                                    ? header[7..] : null;
                                var validator = context.RequestServices.GetRequiredService<EntraIdTokenValidator>();
                                var result = await validator.ValidateTokenAsync(token);
                                if (!result.IsAuthenticated)
                                {
                                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                    await context.Response.WriteAsJsonAsync(new { error = result.ErrorMessage });
                                    return;
                                }

                                IssuedRemoteSession? issued;
                                try
                                {
                                    issued = _sessions.CreateEntraSession(result);
                                }
                                catch (InvalidOperationException ex)
                                {
                                    context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
                                    await context.Response.WriteAsJsonAsync(new { error = ex.Message });
                                    return;
                                }
                                if (issued == null)
                                {
                                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                                    await context.Response.WriteAsJsonAsync(new { error = "The Entra access token has expired." });
                                    return;
                                }

                                SetSessionCookie(context, issued);
                                await context.Response.WriteAsJsonAsync(new { authenticated = true, expiresAt = issued.Session.ExpiresAt });
                            }).RequireRateLimiting("remote-auth");

                            // Auth config endpoint — provides MSAL.js configuration (no auth required)
                            endpoints.MapGet("/api/auth/config", async context =>
                            {
                                var entraValidator = context.RequestServices.GetRequiredService<EntraIdTokenValidator>();
                                if (!entraValidator.IsEnabled)
                                {
                                    await context.Response.WriteAsJsonAsync(new { enabled = false });
                                    return;
                                }

                                var scopeId = string.IsNullOrEmpty(entraValidator.ApiScopeId) ? entraValidator.ClientId : entraValidator.ApiScopeId;
                                await context.Response.WriteAsJsonAsync(new
                                {
                                    enabled = true,
                                    clientId = entraValidator.ClientId,
                                    tenantId = entraValidator.TenantId,
                                    authority = $"https://login.microsoftonline.com/{entraValidator.TenantId}",
                                    scopes = new[] { $"api://{scopeId}/access_as_user" }
                                });
                            });

                            // Detailed health — includes disk space and GC stats (IDEA-019)
                            endpoints.MapGet("/api/health/detailed", async context =>
                            {
                                var process = System.Diagnostics.Process.GetCurrentProcess();
                                var drives = new List<object>();
                                foreach (var d in DriveInfo.GetDrives())
                                {
                                    try
                                    {
                                        if (d.IsReady)
                                            drives.Add(new { name = d.Name, totalGB = d.TotalSize / (1024L * 1024 * 1024), freeGB = d.AvailableFreeSpace / (1024L * 1024 * 1024), format = d.DriveFormat });
                                    }
                                    catch { /* skip inaccessible drives */ }
                                }

                                var gcInfo = GC.GetGCMemoryInfo();
                                await context.Response.WriteAsJsonAsync(new
                                {
                                    status = "healthy",
                                    timestamp = DateTime.UtcNow,
                                    process = new
                                    {
                                        id = process.Id,
                                        name = process.ProcessName,
                                        threads = process.Threads.Count,
                                        handles = process.HandleCount,
                                        totalProcessorTimeSec = (int)process.TotalProcessorTime.TotalSeconds,
                                        workingSetMB = process.WorkingSet64 / (1024 * 1024),
                                        privateMemoryMB = process.PrivateMemorySize64 / (1024 * 1024)
                                    },
                                    gc = new
                                    {
                                        gen0Collections = GC.CollectionCount(0),
                                        gen1Collections = GC.CollectionCount(1),
                                        gen2Collections = GC.CollectionCount(2),
                                        totalAllocatedMB = GC.GetTotalAllocatedBytes(false) / (1024 * 1024),
                                        heapSizeMB = gcInfo.HeapSizeBytes / (1024 * 1024)
                                    },
                                    drives
                                });
                            });

                            // Playback API
                            endpoints.MapGet("/api/playback/now-playing", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                var nowPlaying = await bridge.GetNowPlayingAsync();
                                await context.Response.WriteAsJsonAsync(nowPlaying);
                            });

                            endpoints.MapPost("/api/playback/play", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.PlayAsync();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/pause", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.PauseAsync();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/play-pause", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.PlayPauseAsync();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/next", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.NextAsync();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/previous", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.PreviousAsync();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/seek/{position:double}", async context =>
                            {
                                var position = double.Parse(context.Request.RouteValues["position"]?.ToString() ?? "0");
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.SeekAsync(TimeSpan.FromSeconds(position));
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/volume/{level:double}", async context =>
                            {
                                var level = double.Parse(context.Request.RouteValues["level"]?.ToString() ?? "0.5");
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.SetVolumeAsync(level);
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapGet("/api/playback/queue", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                var queue = await bridge.GetQueueAsync();
                                await context.Response.WriteAsJsonAsync(queue);
                            });

                            endpoints.MapPost("/api/playback/queue/play/{index:int}", async context =>
                            {
                                var index = int.Parse(context.Request.RouteValues["index"]?.ToString() ?? "0");
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.PlayQueueItemAsync(index);
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/shuffle", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.ToggleShuffleAsync();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/playback/repeat", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                await bridge.ToggleRepeatAsync();
                                context.Response.StatusCode = 204;
                            });

                            // Library API
                            endpoints.MapGet("/api/library", async context =>
                            {
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                var library = await bridge.GetLibraryAsync();
                                await context.Response.WriteAsJsonAsync(library);
                            });

                            endpoints.MapGet("/api/library/search", async context =>
                            {
                                var query = context.Request.Query["q"].ToString();
                                var bridge = context.RequestServices.GetRequiredService<IAudioServiceBridge>();
                                var results = await bridge.SearchLibraryAsync(query);
                                await context.Response.WriteAsJsonAsync(results);
                            });

                            // Streaming API
                            endpoints.MapGet("/api/stream", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
                                {
                                    context.Response.StatusCode = 404;
                                    return;
                                }

                                // Security: Only allow audio and video files
                                var ext = Path.GetExtension(filePath).ToLowerInvariant();
                                if (!RemoteLibraryPathPolicy.IsMediaFile(filePath))
                                {
                                    context.Response.StatusCode = 403;
                                    return;
                                }

                                // Get content type
                                var contentType = ext switch
                                {
                                    // Audio types
                                    ".mp3" => "audio/mpeg",
                                    ".flac" => "audio/flac",
                                    ".wav" => "audio/wav",
                                    ".ogg" => "audio/ogg",
                                    ".m4a" => "audio/mp4",
                                    ".aac" => "audio/aac",
                                    ".wma" => "audio/x-ms-wma",
                                    // Video types
                                    ".mp4" => "video/mp4",
                                    ".mkv" => "video/x-matroska",
                                    ".avi" => "video/x-msvideo",
                                    ".mov" => "video/quicktime",
                                    ".wmv" => "video/x-ms-wmv",
                                    ".flv" => "video/x-flv",
                                    ".webm" => "video/webm",
                                    ".mpeg" or ".mpg" => "video/mpeg",
                                    ".m4v" => "video/mp4",
                                    ".3gp" => "video/3gpp",
                                    ".ts" or ".m2ts" => "video/mp2t",
                                    _ => "application/octet-stream"
                                };

                                context.Response.ContentType = contentType;
                                context.Response.Headers.Append("Accept-Ranges", "bytes");

                                var fileInfo = new System.IO.FileInfo(filePath);
                                var fileLength = fileInfo.Length;

                                // Handle range requests for seeking
                                if (context.Request.Headers.ContainsKey("Range"))
                                {
                                    var rangeHeader = context.Request.Headers["Range"].ToString();
                                    var range = rangeHeader.Replace("bytes=", "").Split('-');
                                    var start = long.Parse(range[0]);
                                    var end = range.Length > 1 && !string.IsNullOrEmpty(range[1]) 
                                        ? long.Parse(range[1]) 
                                        : fileLength - 1;

                                    context.Response.StatusCode = 206;
                                    context.Response.Headers.Append("Content-Range", $"bytes {start}-{end}/{fileLength}");
                                    context.Response.Headers.ContentLength = end - start + 1;

                                    using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
                                    fs.Seek(start, SeekOrigin.Begin);
                                    var buffer = new byte[Math.Min(end - start + 1, 64 * 1024)];
                                    var bytesRemaining = end - start + 1;
                                    while (bytesRemaining > 0)
                                    {
                                        var toRead = (int)Math.Min(buffer.Length, bytesRemaining);
                                        var bytesRead = await fs.ReadAsync(buffer.AsMemory(0, toRead));
                                        if (bytesRead == 0) break;
                                        await context.Response.Body.WriteAsync(buffer.AsMemory(0, bytesRead));
                                        bytesRemaining -= bytesRead;
                                    }
                                }
                                else
                                {
                                    context.Response.Headers.ContentLength = fileLength;
                                    await context.Response.SendFileAsync(filePath);
                                }
                            });

                            // SignalR hub for real-time updates
                            endpoints.MapHub<PlatypusHub>("/hub/platypus");

                            // Video Library API
                            endpoints.MapGet("/api/video/library", async context =>
                            {
                                var videoBridge = context.RequestServices.GetRequiredService<IVideoServiceBridge>();
                                var library = await videoBridge.GetVideoLibraryAsync();
                                await context.Response.WriteAsJsonAsync(library);
                            });

                            endpoints.MapGet("/api/video/search", async context =>
                            {
                                var query = context.Request.Query["q"].ToString();
                                var videoBridge = context.RequestServices.GetRequiredService<IVideoServiceBridge>();
                                var results = await videoBridge.SearchVideoLibraryAsync(query);
                                await context.Response.WriteAsJsonAsync(results);
                            });

                            endpoints.MapGet("/api/video/folders", async context =>
                            {
                                var videoBridge = context.RequestServices.GetRequiredService<IVideoServiceBridge>();
                                var folders = await videoBridge.GetVideoFoldersAsync();
                                await context.Response.WriteAsJsonAsync(folders);
                            });

                            endpoints.MapPost("/api/video/rescan", async context =>
                            {
                                var videoBridge = context.RequestServices.GetRequiredService<IVideoServiceBridge>();
                                await videoBridge.RescanLibraryAsync();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapGet("/api/video/thumbnail", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath))
                                {
                                    context.Response.StatusCode = 400;
                                    return;
                                }
                                var videoBridge = context.RequestServices.GetRequiredService<IVideoServiceBridge>();
                                var thumbnail = await videoBridge.GetVideoThumbnailAsync(filePath);
                                if (thumbnail == null)
                                {
                                    context.Response.StatusCode = 404;
                                    return;
                                }
                                await context.Response.WriteAsJsonAsync(new { thumbnail });
                            });

                            // ── Photos API endpoints ──

                            endpoints.MapGet("/api/photos/folders", async context =>
                            {
                                var imgBridge = context.RequestServices.GetRequiredService<IImageBrowserBridge>();
                                var folders = await imgBridge.GetImageFoldersAsync();
                                await context.Response.WriteAsJsonAsync(folders);
                            });

                            endpoints.MapGet("/api/photos", async context =>
                            {
                                var imgBridge = context.RequestServices.GetRequiredService<IImageBrowserBridge>();
                                var folder = context.Request.Query["folder"].ToString();
                                int.TryParse(context.Request.Query["page"], out var page);
                                int.TryParse(context.Request.Query["pageSize"], out var pageSize);
                                if (pageSize <= 0 || pageSize > 200) pageSize = 50;
                                var search = context.Request.Query["q"].ToString();
                                var result = await imgBridge.GetImagesAsync(
                                    string.IsNullOrEmpty(folder) ? null : folder,
                                    page, pageSize,
                                    string.IsNullOrEmpty(search) ? null : search);
                                await context.Response.WriteAsJsonAsync(result);
                            });

                            endpoints.MapGet("/api/photos/thumbnail", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath))
                                {
                                    context.Response.StatusCode = 400;
                                    return;
                                }
                                int.TryParse(context.Request.Query["size"], out var size);
                                if (size <= 0) size = 200;
                                var imgBridge = context.RequestServices.GetRequiredService<IImageBrowserBridge>();
                                var bytes = await imgBridge.GetThumbnailBytesAsync(filePath, size);
                                if (bytes == null)
                                {
                                    context.Response.StatusCode = 404;
                                    return;
                                }
                                context.Response.ContentType = "image/jpeg";
                                context.Response.Headers["Cache-Control"] = "public, max-age=86400";
                                await context.Response.Body.WriteAsync(bytes);
                            });

                            endpoints.MapGet("/api/photos/full", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath))
                                {
                                    context.Response.StatusCode = 400;
                                    return;
                                }
                                var imgBridge = context.RequestServices.GetRequiredService<IImageBrowserBridge>();
                                var bytes = await imgBridge.GetFullImageBytesAsync(filePath);
                                if (bytes == null)
                                {
                                    context.Response.StatusCode = 404;
                                    return;
                                }
                                var ext = System.IO.Path.GetExtension(filePath).ToLowerInvariant();
                                context.Response.ContentType = ext switch
                                {
                                    ".png" => "image/png",
                                    ".gif" => "image/gif",
                                    ".webp" => "image/webp",
                                    ".bmp" => "image/bmp",
                                    ".ico" => "image/x-icon",
                                    ".tiff" => "image/tiff",
                                    _ => "image/jpeg"
                                };
                                context.Response.Headers["Cache-Control"] = "public, max-age=3600";
                                await context.Response.Body.WriteAsync(bytes);
                            });

                            endpoints.MapGet("/api/photos/info", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath))
                                {
                                    context.Response.StatusCode = 400;
                                    return;
                                }
                                var imgBridge = context.RequestServices.GetRequiredService<IImageBrowserBridge>();
                                var info = imgBridge.GetImageInfo(filePath);
                                if (info == null)
                                {
                                    context.Response.StatusCode = 404;
                                    return;
                                }
                                await context.Response.WriteAsJsonAsync(info);
                            });

                            endpoints.MapGet("/api/photos/cache", async context =>
                            {
                                var imgBridge = context.RequestServices.GetRequiredService<IImageBrowserBridge>();
                                await context.Response.WriteAsJsonAsync(imgBridge.GetCacheStats());
                            });

                            endpoints.MapPost("/api/photos/cache/clear", async context =>
                            {
                                var imgBridge = context.RequestServices.GetRequiredService<IImageBrowserBridge>();
                                imgBridge.ClearCache();
                                context.Response.StatusCode = 204;
                            });

                            // ── Vault API endpoints ──

                            endpoints.MapGet("/api/vault/status", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                await context.Response.WriteAsJsonAsync(vault.GetStatus());
                            });

                            endpoints.MapPost("/api/vault/unlock", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<UnlockRequest>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (body?.MasterPassword == null)
                                {
                                    context.Response.StatusCode = 400;
                                    await context.Response.WriteAsJsonAsync(new { error = "Master password required" });
                                    return;
                                }
                                var ok = await vault.UnlockAsync(body.MasterPassword);
                                if (!ok)
                                {
                                    context.Response.StatusCode = 401;
                                    await context.Response.WriteAsJsonAsync(new { error = "Invalid master password" });
                                    return;
                                }
                                await context.Response.WriteAsJsonAsync(vault.GetStatus());
                            }).RequireRateLimiting("vault-unlock");

                            endpoints.MapPost("/api/vault/lock", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                vault.Lock();
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/vault/mfa/verify", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsMfaPending)
                                {
                                    context.Response.StatusCode = 400;
                                    await context.Response.WriteAsJsonAsync(new { error = "No MFA verification pending" });
                                    return;
                                }
                                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<MfaVerifyRequest>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (string.IsNullOrWhiteSpace(body?.Code))
                                {
                                    context.Response.StatusCode = 400;
                                    await context.Response.WriteAsJsonAsync(new { error = "MFA code required" });
                                    return;
                                }
                                if (!vault.VerifyMfa(body.Code.Trim()))
                                {
                                    context.Response.StatusCode = 401;
                                    await context.Response.WriteAsJsonAsync(new { error = "Invalid MFA code" });
                                    return;
                                }
                                await context.Response.WriteAsJsonAsync(vault.GetStatus());
                            }).RequireRateLimiting("vault-unlock");

                            endpoints.MapPost("/api/vault/mfa/cancel", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                vault.CancelMfa();
                                await context.Response.WriteAsJsonAsync(vault.GetStatus());
                            });

                            endpoints.MapGet("/api/vault/items", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var search = context.Request.Query["q"].ToString();
                                var folderId = context.Request.Query["folderId"].ToString();
                                var type = context.Request.Query["type"].ToString();
                                var items = vault.GetItems(
                                    string.IsNullOrEmpty(search) ? null : search,
                                    string.IsNullOrEmpty(folderId) ? null : folderId,
                                    string.IsNullOrEmpty(type) ? null : type);
                                await context.Response.WriteAsJsonAsync(items);
                            });

                            endpoints.MapGet("/api/vault/items/{id}", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var item = vault.GetItem(id);
                                if (item == null) { context.Response.StatusCode = 404; return; }
                                await context.Response.WriteAsJsonAsync(item);
                            });

                            endpoints.MapPost("/api/vault/items", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var dto = await System.Text.Json.JsonSerializer.DeserializeAsync<VaultItemDto>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (dto == null) { context.Response.StatusCode = 400; return; }
                                var result = await vault.AddItemAsync(dto);
                                context.Response.StatusCode = 201;
                                await context.Response.WriteAsJsonAsync(result);
                            });

                            endpoints.MapPut("/api/vault/items/{id}", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var dto = await System.Text.Json.JsonSerializer.DeserializeAsync<VaultItemDto>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (dto == null) { context.Response.StatusCode = 400; return; }
                                var result = await vault.UpdateItemAsync(id, dto);
                                if (result == null) { context.Response.StatusCode = 404; return; }
                                await context.Response.WriteAsJsonAsync(result);
                            });

                            endpoints.MapDelete("/api/vault/items/{id}", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var ok = await vault.DeleteItemAsync(id);
                                context.Response.StatusCode = ok ? 204 : 404;
                            });

                            endpoints.MapGet("/api/vault/folders", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                await context.Response.WriteAsJsonAsync(vault.GetFolders());
                            });

                            endpoints.MapGet("/api/vault/totp/{id}", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var code = vault.GetTotpCode(id);
                                if (code == null) { context.Response.StatusCode = 404; return; }
                                await context.Response.WriteAsJsonAsync(new { code, remaining = Vault.TotpService.GetRemainingSeconds() });
                            });

                            endpoints.MapGet("/api/vault/authenticator", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                await context.Response.WriteAsJsonAsync(vault.GetAuthenticatorEntries());
                            });

                            endpoints.MapPost("/api/vault/authenticator", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<AddAuthRequest>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (body?.OtpAuthUri == null) { context.Response.StatusCode = 400; return; }
                                var result = await vault.AddAuthenticatorEntryAsync(body.OtpAuthUri);
                                if (result == null)
                                {
                                    context.Response.StatusCode = 400;
                                    await context.Response.WriteAsJsonAsync(new { error = "Invalid OTP Auth URI" });
                                    return;
                                }
                                context.Response.StatusCode = 201;
                                await context.Response.WriteAsJsonAsync(result);
                            });

                            endpoints.MapDelete("/api/vault/authenticator/{id}", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                if (!vault.IsUnlocked) { context.Response.StatusCode = 401; return; }
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var ok = await vault.DeleteAuthenticatorEntryAsync(id);
                                context.Response.StatusCode = ok ? 204 : 404;
                            });

                            endpoints.MapGet("/api/vault/generate", async context =>
                            {
                                var vault = context.RequestServices.GetRequiredService<IVaultServiceBridge>();
                                int.TryParse(context.Request.Query["length"], out var length);
                                if (length < 8 || length > 128) length = 20;
                                var upper = context.Request.Query["upper"] != "false";
                                var lower = context.Request.Query["lower"] != "false";
                                var numbers = context.Request.Query["numbers"] != "false";
                                var special = context.Request.Query["special"] != "false";
                                var password = vault.GeneratePassword(length, upper, lower, numbers, special);
                                await context.Response.WriteAsJsonAsync(new { password });
                            });

                            // ── Playlist API endpoints ──

                            endpoints.MapGet("/api/playlists", async context =>
                            {
                                var plSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaylistService>();
                                var playlists = await plSvc.GetAllAsync();
                                await context.Response.WriteAsJsonAsync(playlists.Select(p => new
                                {
                                    p.Id, p.Name, p.Description, p.IsCollection, type = p.Type.ToString(),
                                    p.ItemCount, p.TotalDurationSeconds, p.CreatedAt, p.UpdatedAt
                                }));
                            });

                            endpoints.MapGet("/api/playlists/{id}", async context =>
                            {
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var plSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaylistService>();
                                var playlist = await plSvc.GetByIdAsync(id);
                                if (playlist == null) { context.Response.StatusCode = 404; return; }
                                await context.Response.WriteAsJsonAsync(playlist);
                            });

                            endpoints.MapPost("/api/playlists", async context =>
                            {
                                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<CreatePlaylistRequest>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (body == null || string.IsNullOrWhiteSpace(body.Name)) { context.Response.StatusCode = 400; return; }
                                var plSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaylistService>();
                                var playlist = await plSvc.CreateAsync(body.Name, body.Description, body.IsCollection);
                                context.Response.StatusCode = 201;
                                await context.Response.WriteAsJsonAsync(playlist);
                            });

                            endpoints.MapDelete("/api/playlists/{id}", async context =>
                            {
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var plSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaylistService>();
                                var ok = await plSvc.DeleteAsync(id);
                                context.Response.StatusCode = ok ? 204 : 404;
                            });

                            endpoints.MapPost("/api/playlists/{id}/items", async context =>
                            {
                                var id = context.Request.RouteValues["id"]?.ToString();
                                if (id == null) { context.Response.StatusCode = 400; return; }
                                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<AddPlaylistItemRequest>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (body == null || string.IsNullOrWhiteSpace(body.FilePath)) { context.Response.StatusCode = 400; return; }
                                var plSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaylistService>();
                                var item = new PlatypusTools.Core.Services.PlaylistItem
                                {
                                    FilePath = body.FilePath,
                                    Title = body.Title ?? System.IO.Path.GetFileNameWithoutExtension(body.FilePath),
                                    Artist = body.Artist ?? "",
                                    Album = body.Album ?? "",
                                    DurationSeconds = body.DurationSeconds
                                };
                                var ok = await plSvc.AddItemAsync(id, item);
                                context.Response.StatusCode = ok ? 201 : 404;
                            });

                            endpoints.MapDelete("/api/playlists/{id}/items", async context =>
                            {
                                var id = context.Request.RouteValues["id"]?.ToString();
                                var filePath = context.Request.Query["path"].ToString();
                                if (id == null || string.IsNullOrEmpty(filePath)) { context.Response.StatusCode = 400; return; }
                                var plSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaylistService>();
                                var ok = await plSvc.RemoveItemAsync(id, filePath);
                                context.Response.StatusCode = ok ? 204 : 404;
                            });

                            // ── Playback History API endpoints ──

                            endpoints.MapGet("/api/history/recent", async context =>
                            {
                                var hSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaybackHistoryService>();
                                int.TryParse(context.Request.Query["count"], out var count);
                                if (count <= 0) count = 50;
                                var typeStr = context.Request.Query["type"].ToString();
                                PlatypusTools.Core.Services.MediaType? typeFilter = null;
                                if (Enum.TryParse<PlatypusTools.Core.Services.MediaType>(typeStr, true, out var mt))
                                    typeFilter = mt;
                                var items = await hSvc.GetRecentAsync(count, typeFilter);
                                await context.Response.WriteAsJsonAsync(items);
                            });

                            endpoints.MapGet("/api/history/in-progress", async context =>
                            {
                                var hSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaybackHistoryService>();
                                var typeStr = context.Request.Query["type"].ToString();
                                PlatypusTools.Core.Services.MediaType? typeFilter = null;
                                if (Enum.TryParse<PlatypusTools.Core.Services.MediaType>(typeStr, true, out var mt))
                                    typeFilter = mt;
                                var items = await hSvc.GetInProgressAsync(typeFilter);
                                await context.Response.WriteAsJsonAsync(items);
                            });

                            endpoints.MapGet("/api/history/most-played", async context =>
                            {
                                var hSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaybackHistoryService>();
                                int.TryParse(context.Request.Query["count"], out var count);
                                if (count <= 0) count = 50;
                                var items = await hSvc.GetMostPlayedAsync(count);
                                await context.Response.WriteAsJsonAsync(items);
                            });

                            endpoints.MapPost("/api/history/record", async context =>
                            {
                                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<RecordPlaybackRequest>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (body == null || string.IsNullOrWhiteSpace(body.FilePath)) { context.Response.StatusCode = 400; return; }
                                var hSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaybackHistoryService>();
                                PlatypusTools.Core.Services.MediaType mediaType = PlatypusTools.Core.Services.MediaType.Unknown;
                                Enum.TryParse(body.MediaType, true, out mediaType);
                                await hSvc.RecordPlaybackAsync(body.FilePath, body.Title ?? "", body.Artist ?? "", body.Album ?? "",
                                    mediaType, body.DurationSeconds, body.PositionSeconds,
                                    body.SeriesName, body.SeasonNumber, body.EpisodeNumber);
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapPost("/api/history/position", async context =>
                            {
                                var body = await System.Text.Json.JsonSerializer.DeserializeAsync<UpdatePositionRequest>(
                                    context.Request.Body, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                                if (body == null || string.IsNullOrWhiteSpace(body.FilePath)) { context.Response.StatusCode = 400; return; }
                                var hSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaybackHistoryService>();
                                await hSvc.UpdatePositionAsync(body.FilePath, body.PositionSeconds);
                                context.Response.StatusCode = 204;
                            });

                            endpoints.MapGet("/api/history/resume", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath)) { context.Response.StatusCode = 400; return; }
                                var hSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.PlaybackHistoryService>();
                                var position = await hSvc.GetResumePositionAsync(filePath);
                                await context.Response.WriteAsJsonAsync(new { filePath, resumePositionSeconds = position });
                            });

                            // ── Subtitle API endpoints ──

                            endpoints.MapGet("/api/subtitles/tracks", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath)) { context.Response.StatusCode = 400; return; }
                                var subSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.SubtitleService>();
                                var tracks = await subSvc.GetSubtitleTracksAsync(filePath);
                                await context.Response.WriteAsJsonAsync(tracks);
                            });

                            endpoints.MapGet("/api/subtitles/content", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath)) { context.Response.StatusCode = 400; return; }
                                int.TryParse(context.Request.Query["track"], out var trackIndex);
                                var subSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.SubtitleService>();
                                var tracks = await subSvc.GetSubtitleTracksAsync(filePath);
                                var track = tracks.FirstOrDefault(t => t.Index == trackIndex);
                                if (track == null) { context.Response.StatusCode = 404; return; }
                                var content = await subSvc.GetSubtitleContentAsync(filePath, track);
                                if (content == null) { context.Response.StatusCode = 404; return; }
                                context.Response.ContentType = "text/vtt";
                                await context.Response.WriteAsync(content);
                            });

                            // ── Content Organization (TV Series hierarchy) ──

                            endpoints.MapGet("/api/content/organized", async context =>
                            {
                                var videoBridge = context.RequestServices.GetRequiredService<IVideoServiceBridge>();
                                var videos = await videoBridge.GetVideoLibraryAsync();
                                var contentSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.ContentOrganizationService>();
                                var videoFiles = videos.Select(v => new PlatypusTools.Core.Services.VideoFileInfo
                                {
                                    FilePath = v.FilePath,
                                    DurationSeconds = v.DurationSeconds,
                                    FileSizeBytes = v.FileSizeBytes,
                                    ThumbnailBase64 = v.ThumbnailBase64
                                });
                                var library = contentSvc.OrganizeContent(videoFiles);
                                await context.Response.WriteAsJsonAsync(library);
                            });

                            // ── Transcode API endpoints ──

                            endpoints.MapGet("/api/transcode/check", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath)) { context.Response.StatusCode = 400; return; }
                                var needsTranscode = PlatypusTools.Core.Services.TranscodingService.NeedsTranscoding(filePath);
                                var transSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.TranscodingService>();
                                var cached = transSvc.GetCachedTranscode(filePath);
                                await context.Response.WriteAsJsonAsync(new
                                {
                                    needsTranscoding = needsTranscode,
                                    hasCachedTranscode = cached != null,
                                    cachedPath = cached
                                });
                            });

                            endpoints.MapGet("/api/transcode/stream", async context =>
                            {
                                var filePath = context.Request.Query["path"].ToString();
                                if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
                                {
                                    context.Response.StatusCode = 404;
                                    return;
                                }

                                var transSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.TranscodingService>();
                                var transcodedPath = transSvc.GetCachedTranscode(filePath)
                                    ?? await transSvc.TranscodeAsync(filePath);

                                if (transcodedPath == null || !System.IO.File.Exists(transcodedPath))
                                {
                                    // Fall back to original file
                                    transcodedPath = filePath;
                                }

                                // Stream the file with Range support
                                context.Response.ContentType = "video/mp4";
                                context.Response.Headers.Append("Accept-Ranges", "bytes");
                                var fileInfo = new System.IO.FileInfo(transcodedPath);
                                var fileLength = fileInfo.Length;

                                if (context.Request.Headers.ContainsKey("Range"))
                                {
                                    var rangeHeader = context.Request.Headers["Range"].ToString();
                                    var range = rangeHeader.Replace("bytes=", "").Split('-');
                                    var start = long.Parse(range[0]);
                                    var end = range.Length > 1 && !string.IsNullOrEmpty(range[1])
                                        ? long.Parse(range[1])
                                        : fileLength - 1;

                                    context.Response.StatusCode = 206;
                                    context.Response.Headers.Append("Content-Range", $"bytes {start}-{end}/{fileLength}");
                                    context.Response.Headers.ContentLength = end - start + 1;

                                    using var fs = new FileStream(transcodedPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                                    fs.Seek(start, SeekOrigin.Begin);
                                    var buffer = new byte[Math.Min(end - start + 1, 64 * 1024)];
                                    var bytesRemaining = end - start + 1;
                                    while (bytesRemaining > 0)
                                    {
                                        var toRead = (int)Math.Min(buffer.Length, bytesRemaining);
                                        var bytesRead = await fs.ReadAsync(buffer.AsMemory(0, toRead));
                                        if (bytesRead == 0) break;
                                        await context.Response.Body.WriteAsync(buffer.AsMemory(0, bytesRead));
                                        bytesRemaining -= bytesRead;
                                    }
                                }
                                else
                                {
                                    context.Response.Headers.ContentLength = fileLength;
                                    await context.Response.SendFileAsync(transcodedPath);
                                }
                            });

                            endpoints.MapGet("/api/transcode/cache-info", async context =>
                            {
                                var transSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.TranscodingService>();
                                var size = transSvc.GetCacheSize();
                                await context.Response.WriteAsJsonAsync(new
                                {
                                    cacheSizeBytes = size,
                                    cacheSizeMB = size / (1024.0 * 1024.0)
                                });
                            });

                            endpoints.MapPost("/api/transcode/cache/clear", async context =>
                            {
                                var transSvc = context.RequestServices.GetRequiredService<PlatypusTools.Core.Services.TranscodingService>();
                                var freed = transSvc.ClearCache();
                                await context.Response.WriteAsJsonAsync(new { freedBytes = freed });
                            });
                        });
                    });
                })
                .ConfigureLogging(logging =>
                {
                    logging.ClearProviders();
                    logging.SetMinimumLevel(Microsoft.Extensions.Logging.LogLevel.Warning);
                })
                .Build();

            await _host.StartAsync(_cts.Token);
            _isRunning = true;

            // Wire up IHubContext to AudioServiceBridge for background broadcasting
            // IHubContext<PlatypusHub> is a singleton that's always valid (unlike transient Hub instances)
            var bridge = _host.Services.GetRequiredService<IAudioServiceBridge>();
            if (bridge is AudioServiceBridge audioBridge)
            {
                var hubContext = _host.Services.GetRequiredService<IHubContext<PlatypusHub>>();
                audioBridge.SetHubContext(hubContext);
            }

            Log($"Platypus Remote Server started at {ServerUrl}");
            ServerStateChanged?.Invoke(this, true);

            // Check Tailscale availability
            var tailscaleStatus = TailscaleHelper.GetStatus();
            if (tailscaleStatus.IsConnected)
            {
                var tailscaleUrl = TailscaleHelper.GetRemoteUrl(_port);
                Log($"Tailscale detected! Remote access available at: {tailscaleUrl}");
            }
            else if (tailscaleStatus.IsInstalled)
            {
                Log("Tailscale installed but not connected. Connect Tailscale for remote access.");
            }
        }
        catch (Exception ex)
        {
            Log($"Failed to start server: {ex.Message}");
            throw;
        }
    }

    public async Task StopAsync()
    {
        if (!_isRunning || _host == null) return;

        try
        {
            Log("Stopping Platypus Remote Server...");
            _cts.Cancel();
            await RevokeRemoteSessionsAsync();
            await _host.StopAsync();
            _isRunning = false;
            Log("Platypus Remote Server stopped");
            ServerStateChanged?.Invoke(this, false);
        }
        catch (Exception ex)
        {
            Log($"Error stopping server: {ex.Message}");
        }
    }

    public string GeneratePairingCode()
    {
        if (!DirectPairingAvailable)
            throw new InvalidOperationException("Start the remote server without an identity provider to use direct pairing.");
        return _sessions.CreatePairingCode();
    }

    public async Task RevokeRemoteSessionsAsync()
    {
        _sessions.RevokeAll();
        await _vaultRequestLock.WaitAsync();
        try
        {
            if (_host != null && _vaultOwner != null)
                _host.Services.GetRequiredService<IVaultServiceBridge>().Lock();
            _vaultOwner = null;
        }
        finally
        {
            _vaultRequestLock.Release();
        }
    }

    private static void SetSessionCookie(HttpContext context, IssuedRemoteSession issued)
    {
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Cookies.Append(RemoteSessionManager.CookieName, issued.Token, new CookieOptions
        {
            HttpOnly = true,
            Secure = true,
            SameSite = SameSiteMode.Strict,
            Path = "/",
            Expires = issued.Session.ExpiresAt,
            IsEssential = true
        });
    }

    private sealed class PairingRequest
    {
        public string? Code { get; set; }
    }

    internal void OnClientConnected(RemoteClientInfo client)
    {
        Log($"Client connected: {client.UserAgent} from {client.IpAddress}");
        ClientConnected?.Invoke(this, client);
    }

    internal void OnClientDisconnected(string connectionId)
    {
        Log($"Client disconnected: {connectionId}");
        ClientDisconnected?.Invoke(this, connectionId);
    }

    private void Log(string message)
    {
        LogMessage?.Invoke(this, $"[{DateTime.Now:HH:mm:ss}] {message}");
        System.Diagnostics.Debug.WriteLine($"[PlatypusRemote] {message}");
    }

    /// <summary>
    /// Serves PWA files from embedded resources.
    /// </summary>
    private static async Task<bool> ServeEmbeddedResourceAsync(HttpContext context, string path)
    {
        // Map URL paths to embedded resource names
        var resourceMap = new Dictionary<string, (string ResourceName, string ContentType)>
        {
            ["/"] = ("PlatypusTools.UI.Resources.Remote.index.html", "text/html"),
            ["/index.html"] = ("PlatypusTools.UI.Resources.Remote.index.html", "text/html"),
            ["/app.js"] = ("PlatypusTools.UI.Resources.Remote.app.js", "application/javascript"),
            ["/manifest.json"] = ("PlatypusTools.UI.Resources.Remote.manifest.json", "application/json"),
            ["/sw.js"] = ("PlatypusTools.UI.Resources.Remote.sw.js", "application/javascript"),
            ["/authentication/redirect.html"] = ("PlatypusTools.UI.Resources.Remote.entra-redirect.html", "text/html"),
            ["/msal-browser.min.js"] = ("PlatypusTools.UI.Resources.Remote.msal-browser.min.js", "application/javascript"),
            ["/msal-redirect-bridge.min.js"] = ("PlatypusTools.UI.Resources.Remote.msal-redirect-bridge.min.js", "application/javascript")
        };

        // Handle icon requests with a placeholder
        if (path == "/icon-192.png" || path == "/icon-512.png")
        {
            return await ServeIconAsync(context);
        }

        if (!resourceMap.TryGetValue(path, out var resource))
            return false;

        var assembly = Assembly.GetExecutingAssembly();
        using var stream = assembly.GetManifestResourceStream(resource.ResourceName);
        
        if (stream == null)
            return false;

        context.Response.ContentType = resource.ContentType;
        // Always revalidate so remote clients (phones/PWA) never run a stale app.js/index.html.
        context.Response.Headers["Cache-Control"] = "no-store, no-cache, must-revalidate";
        context.Response.Headers["Pragma"] = "no-cache";
        await stream.CopyToAsync(context.Response.Body);
        return true;
    }

    /// <summary>
    /// Generates a simple PNG icon (platypus emoji placeholder).
    /// </summary>
    private static async Task<bool> ServeIconAsync(HttpContext context)
    {
        // Return a simple 1x1 transparent PNG for now
        // The PWA will still work, just without a custom icon
        context.Response.ContentType = "image/png";
        var emptyPng = Convert.FromBase64String(
            "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
        await context.Response.Body.WriteAsync(emptyPng);
        return true;
    }

    public void Dispose()
    {
        _cts.Cancel();
        _sessions.RevokeAll();
        _host?.Dispose();
        _cts.Dispose();
    }
}

/// <summary>
/// Information about a connected remote client.
/// </summary>
public class RemoteClientInfo
{
    public string ConnectionId { get; set; } = string.Empty;
    public string IpAddress { get; set; } = string.Empty;
    public string UserAgent { get; set; } = string.Empty;
    public DateTime ConnectedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>Request body for vault unlock.</summary>
internal class UnlockRequest
{
    public string? MasterPassword { get; set; }
}

/// <summary>Request body for adding an authenticator entry via OTP Auth URI.</summary>
internal class AddAuthRequest
{
    public string? OtpAuthUri { get; set; }
}

/// <summary>Request body for MFA code verification.</summary>
internal class MfaVerifyRequest
{
    public string? Code { get; set; }
}

/// <summary>Request body for creating a playlist or collection.</summary>
internal class CreatePlaylistRequest
{
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsCollection { get; set; }
}

/// <summary>Request body for adding an item to a playlist.</summary>
internal class AddPlaylistItemRequest
{
    public string FilePath { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public double DurationSeconds { get; set; }
}

/// <summary>Request body for recording playback history.</summary>
internal class RecordPlaybackRequest
{
    public string FilePath { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string? Artist { get; set; }
    public string? Album { get; set; }
    public string? MediaType { get; set; }
    public double DurationSeconds { get; set; }
    public double PositionSeconds { get; set; }
    public string? SeriesName { get; set; }
    public int? SeasonNumber { get; set; }
    public int? EpisodeNumber { get; set; }
}

/// <summary>Request body for updating playback position.</summary>
internal class UpdatePositionRequest
{
    public string FilePath { get; set; } = string.Empty;
    public double PositionSeconds { get; set; }
}
