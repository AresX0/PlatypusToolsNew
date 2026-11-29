using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Azure.Core;

namespace PlatypusTools.Core.Services.Intune;

public sealed class IntuneGraphException(string message, int? statusCode = null) : Exception(message)
{
    public int? StatusCode { get; } = statusCode;
}

public sealed class IntuneGraphClient(HttpClient http, TokenCredential credential, string[]? scopes = null)
{
    private readonly TokenRequestContext _tokenRequest = new(scopes ??
    [
        "https://graph.microsoft.com/DeviceManagementApps.ReadWrite.All",
        "https://graph.microsoft.com/Group.Read.All"
    ]);

    public Task<JsonNode?> GetAsync(string path, bool beta, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Get, Resolve(path, beta), null, ct);

    public Task<JsonNode?> PostAsync(string path, JsonNode? body, bool beta, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Post, Resolve(path, beta), body, ct);

    public Task<JsonNode?> PatchAsync(string path, JsonNode body, bool beta, CancellationToken ct = default) =>
        SendAsync(HttpMethod.Patch, Resolve(path, beta), body, ct);

    public async IAsyncEnumerable<JsonNode> ListAsync(
        string path, bool beta, [EnumeratorCancellation] CancellationToken ct = default)
    {
        string? url = Resolve(path, beta);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        while (url is not null)
        {
            if (!seen.Add(url))
                throw new IntuneGraphException("Graph pagination returned a repeated link.");
            var page = await SendAsync(HttpMethod.Get, Resolve(url, beta), null, ct);
            if (page?["value"] is not JsonArray values)
                throw new IntuneGraphException("Graph returned an invalid collection.");
            foreach (var item in values)
            {
                if (item is null) continue;
                if (++count > 10_000)
                    throw new IntuneGraphException("The Graph collection exceeds the 10,000-item safety limit.");
                yield return item;
            }
            url = page["@odata.nextLink"]?.GetValue<string>();
        }
    }

    private static string Resolve(string path, bool beta)
    {
        var value = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? path
            : $"https://graph.microsoft.com/{(beta ? "beta" : "v1.0")}/{path.TrimStart('/')}";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps
            || !uri.Host.Equals("graph.microsoft.com", StringComparison.OrdinalIgnoreCase)
            || !uri.IsDefaultPort || !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Fragment))
            throw new IntuneGraphException("Refusing to send a Graph token to an untrusted URL.");
        return uri.AbsoluteUri;
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string url, JsonNode? body, CancellationToken ct)
    {
        var token = await credential.GetTokenAsync(_tokenRequest, ct);
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Token);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        if (body is not null)
            request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
            throw new IntuneGraphException($"Graph returned HTTP {(int)response.StatusCode}.", (int)response.StatusCode);
        var content = await response.Content.ReadAsStringAsync(ct);
        if (string.IsNullOrWhiteSpace(content))
            return null;
        try
        {
            return JsonNode.Parse(content) ?? throw new JsonException("Empty JSON response.");
        }
        catch (JsonException ex)
        {
            throw new IntuneGraphException("Graph returned invalid JSON: " + ex.Message);
        }
    }
}
