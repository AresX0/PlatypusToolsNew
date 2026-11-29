using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace PlatypusTools.UI.Services.RemoteServer;

internal static class RemoteDesktopAuthentication
{
    internal static Uri CreateOrigin(string host, int port, bool useHttps)
    {
        var trimmed = host.Trim();
        if (trimmed.Length == 0 || port is < 1 or > 65535
            || trimmed.IndexOfAny(['/', '\\', '@', '?', '#']) >= 0)
            throw new ArgumentException("Enter a valid host and port.");
        var builder = new UriBuilder(useHttps ? "https" : "http", trimmed, port);
        if (Uri.CheckHostName(builder.Uri.Host) == UriHostNameType.Unknown)
            throw new ArgumentException("Enter a valid hostname or IP address.");
        return builder.Uri;
    }

    internal static async Task PairAsync(HttpClient client, Uri origin, string code, CancellationToken cancellationToken)
    {
        if (origin.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Pairing requires HTTPS.");
        if (string.IsNullOrWhiteSpace(code))
            throw new InvalidOperationException("Enter the pairing code generated on the remote computer.");

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/api/auth/pair"));
        request.Headers.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
        request.Content = JsonContent.Create(new { code });
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    internal static async Task<RemoteEntraConfiguration> GetEntraConfigurationAsync(
        HttpClient client, Uri origin, CancellationToken cancellationToken)
    {
        if (origin.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Entra ID authentication requires HTTPS.");

        using var response = await client.GetAsync(new Uri(origin, "/api/auth/config"), cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        var config = await response.Content.ReadFromJsonAsync<RemoteEntraConfiguration>(cancellationToken: cancellationToken);
        if (config == null || !config.Enabled || string.IsNullOrWhiteSpace(config.ClientId)
            || config.Scopes == null || config.Scopes.Length == 0
            || !Uri.TryCreate(config.Authority, UriKind.Absolute, out var authority)
            || authority.Scheme != Uri.UriSchemeHttps
            || !string.Equals(authority.Host, "login.microsoftonline.com", StringComparison.OrdinalIgnoreCase)
            || authority.UserInfo.Length != 0 || authority.Port != 443)
            throw new InvalidOperationException("The remote server returned an invalid Entra ID configuration.");
        return config;
    }

    internal static async Task ExchangeEntraTokenAsync(
        HttpClient client, Uri origin, string token, CancellationToken cancellationToken)
    {
        if (origin.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("Entra ID authentication requires HTTPS.");
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(origin, "/api/auth/entra-session"));
        request.Headers.Add("Origin", origin.GetLeftPart(UriPartial.Authority));
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        using var response = await client.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
            return;

        string? error = null;
        try
        {
            var result = await response.Content.ReadFromJsonAsync<RemoteAuthError>(cancellationToken: cancellationToken);
            error = result?.Error ?? result?.Message;
        }
        catch (JsonException)
        {
            // Some reverse proxies return non-JSON errors.
        }
        throw new HttpRequestException(error ?? $"Remote authentication failed (HTTP {(int)response.StatusCode}).");
    }

    private sealed class RemoteAuthError
    {
        public string? Error { get; set; }
        public string? Message { get; set; }
    }
}

internal sealed class RemoteEntraConfiguration
{
    public bool Enabled { get; set; }
    public string ClientId { get; set; } = "";
    public string Authority { get; set; } = "";
    public string[] Scopes { get; set; } = Array.Empty<string>();
}
