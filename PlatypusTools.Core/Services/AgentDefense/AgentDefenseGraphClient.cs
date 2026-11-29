using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;

namespace PlatypusTools.Core.Services.AgentDefense;

public sealed class AgentDefenseGraphException : Exception
{
    public AgentDefenseGraphException(string message, int? statusCode = null) : base(message) => StatusCode = statusCode;
    public int? StatusCode { get; }
}

public sealed class AgentDefenseGraphClient
{
    private readonly HttpClient _http;
    private readonly TokenCredential _credential;
    private readonly TokenRequestContext _tokenRequest;

    public AgentDefenseGraphClient(HttpClient http, TokenCredential credential, string[] scopes)
    {
        _http = http;
        _credential = credential;
        _tokenRequest = new TokenRequestContext(scopes);
    }

    internal static bool IsGraphUrl(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Equals("graph.microsoft.com", StringComparison.OrdinalIgnoreCase)
        && uri.IsDefaultPort
        && string.IsNullOrEmpty(uri.UserInfo);

    private static string MakeUrl(string path, bool beta)
    {
        var url = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? path
            : $"https://graph.microsoft.com/{(beta ? "beta" : "v1.0")}/{path.TrimStart('/')}";
        if (!IsGraphUrl(url))
            throw new AgentDefenseGraphException("Refusing a Microsoft Graph request to an untrusted URL.");
        return url;
    }

    private async Task<JsonNode> SendAsync(string url, CancellationToken ct)
    {
        if (!IsGraphUrl(url))
            throw new AgentDefenseGraphException("Refusing to send a token to an untrusted URL.");

        var token = await _credential.GetTokenAsync(_tokenRequest, ct);
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new AgentDefenseGraphException($"Microsoft Graph returned HTTP {(int)response.StatusCode}.", (int)response.StatusCode);

        var content = await response.Content.ReadAsStringAsync(ct);
        return JsonNode.Parse(content) ?? throw new JsonException("Microsoft Graph returned an empty response.");
    }

    public Task<JsonNode> GetAsync(string relative, bool beta = true, CancellationToken ct = default) =>
        SendAsync(MakeUrl(relative, beta), ct);

    public async IAsyncEnumerable<JsonNode> PagedAsync(
        string relative, bool beta = true, [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? url = MakeUrl(relative, beta);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (url is not null)
        {
            if (!seen.Add(url))
                throw new AgentDefenseGraphException("Microsoft Graph pagination returned a repeated link.");
            var page = await SendAsync(url, ct);
            if (page["value"] is not JsonArray values)
                throw new JsonException("Microsoft Graph returned an invalid collection.");
            foreach (var item in values)
                if (item is not null) yield return item;
            url = page["@odata.nextLink"]?.GetValue<string>();
        }
    }
}
