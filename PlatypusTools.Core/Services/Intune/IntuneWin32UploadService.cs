using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace PlatypusTools.Core.Services.Intune;

public sealed record IntuneWin32Options(
    string TenantId, string PackagePath, string DisplayName, string Description, string Publisher,
    string InstallCommand, string UninstallCommand, string RunAsAccount, string Architectures,
    string MinimumWindowsRelease, string DetectionType, string DetectionPath, string DetectionName,
    string ProductCode);

public sealed record IntuneWin32Preview(
    IntuneWin32Options Options, string PackageSha256, string SetupFile, string PayloadName,
    long OriginalBytes, long EncryptedBytes);

public sealed class IntuneUploadException(string message, string? appId, Exception innerException)
    : Exception(message, innerException)
{
    public string? AppId { get; } = appId;
}

public sealed class IntuneWin32UploadService(IntuneGraphClient graph, HttpClient storage)
{
    private const int ChunkSize = 4 * 1024 * 1024;
    private const string Apps = "deviceAppManagement/mobileApps";
    private const string Cast = "microsoft.graph.win32LobApp";

    public async Task<IntuneWin32Preview> PreviewAsync(IntuneWin32Options options, CancellationToken ct = default)
    {
        Validate(options);
        using var package = await IntuneWin32Package.OpenAsync(options.PackagePath, ct);
        await EnsureNameAvailableAsync(options.DisplayName, ct);
        return new(options, package.Sha256, package.SetupFile, package.FileName,
            package.OriginalSize, package.EncryptedSize);
    }

    public async Task<string> UploadAsync(
        IntuneWin32Preview preview, bool confirmed, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (!confirmed)
            throw new InvalidOperationException("Explicit confirmation is required before creating an Intune application.");
        Validate(preview.Options);
        using var package = await IntuneWin32Package.OpenAsync(preview.Options.PackagePath, ct);
        if (!package.Sha256.Equals(preview.PackageSha256, StringComparison.Ordinal))
            throw new InvalidOperationException("The package changed after preview; preview it again.");
        await EnsureNameAvailableAsync(preview.Options.DisplayName, ct);
        if (storage.DefaultRequestHeaders.Authorization is not null)
            throw new InvalidOperationException("The storage client must not carry a Graph authorization header.");

        string? appId = null;
        var creationAttempted = false;
        try
        {
            progress?.Report("Creating an unassigned application...");
            creationAttempted = true;
            var app = await graph.PostAsync(Apps, BuildApp(preview.Options, package), beta: false, ct);
            appId = SafeId(app?["id"], "application");
            var contentRoot = $"{Apps}/{appId}/{Cast}/contentVersions";
            var version = await graph.PostAsync(contentRoot, new JsonObject(), beta: false, ct);
            var versionId = SafeId(version?["id"], "content version");
            var files = $"{contentRoot}/{versionId}/files";
            var file = await graph.PostAsync(files, new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.mobileAppContentFile",
                ["name"] = package.FileName,
                ["size"] = package.OriginalSize,
                ["sizeEncrypted"] = package.EncryptedSize,
                ["isDependency"] = false
            }, beta: false, ct);
            var fileId = SafeId(file?["id"], "content file");
            var filePath = $"{files}/{fileId}";

            progress?.Report("Waiting for secure upload storage...");
            var ready = await WaitForFileStateAsync(filePath, "azureStorageUriRequest", ct);
            var destination = ReadDestination(ready);
            await using var payload = package.OpenPayload();
            await UploadBlocksAsync(payload, package.EncryptedSize, filePath, destination, progress, ct);

            progress?.Report("Committing encrypted content...");
            await graph.PostAsync(filePath + "/commit", new JsonObject
            {
                ["fileEncryptionInfo"] = package.Encryption.DeepClone()
            }, beta: false, ct);
            await WaitForFileStateAsync(filePath, "commitFile", ct);
            await graph.PatchAsync($"{Apps}/{appId}", new JsonObject
            {
                ["@odata.type"] = "#" + Cast,
                ["committedContentVersion"] = versionId
            }, beta: false, ct);
            progress?.Report("Waiting for Intune to publish the application...");
            await WaitForPublicationAsync(appId, ct);
            return appId;
        }
        catch (Exception ex) when (creationAttempted)
        {
            var detail = appId is null
                ? "The create request may have reached Intune. Check the tenant for an incomplete application before retrying."
                : $"An incomplete or processing application may remain in Intune (ID: {appId}). Review it before retrying.";
            throw new IntuneUploadException(detail + " " + ex.Message, appId, ex);
        }
    }

    private static void Validate(IntuneWin32Options options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!Guid.TryParse(options.TenantId, out _))
            throw new ArgumentException("Enter the specific tenant ID as a GUID.");
        if (!File.Exists(options.PackagePath)
            || !Path.GetExtension(options.PackagePath).Equals(".intunewin", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose an existing .intunewin package.");
        if (string.IsNullOrWhiteSpace(options.DisplayName) || string.IsNullOrWhiteSpace(options.Description)
            || string.IsNullOrWhiteSpace(options.Publisher))
            throw new ArgumentException("Display name, description, and publisher are required.");
        if (string.IsNullOrWhiteSpace(options.InstallCommand) || string.IsNullOrWhiteSpace(options.UninstallCommand))
            throw new ArgumentException("Explicit install and uninstall commands are required.");
        if (options.RunAsAccount is not ("system" or "user")
            || options.Architectures is not ("x64" or "x86" or "x86,x64" or "arm64"))
            throw new ArgumentException("Choose a supported install context and architecture.");
        if (!Regex.IsMatch(options.MinimumWindowsRelease ?? "", @"^Windows(10|11)_[A-Za-z0-9]{2,10}$",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            throw new ArgumentException("Enter a minimum Windows release such as Windows10_20H2.");
        if (options.DetectionType == "MSI")
        {
            if (!Guid.TryParse(options.ProductCode, out _))
                throw new ArgumentException("MSI detection requires a product-code GUID.");
        }
        else if (options.DetectionType == "File")
        {
            if (string.IsNullOrWhiteSpace(options.DetectionPath) || string.IsNullOrWhiteSpace(options.DetectionName)
                || options.DetectionName.IndexOfAny(['/', '\\', ':']) >= 0)
                throw new ArgumentException("File detection requires a folder path and a file or folder name.");
        }
        else
            throw new ArgumentException("Choose MSI or file-existence detection.");
    }

    private async Task EnsureNameAvailableAsync(string name, CancellationToken ct)
    {
        var filter = Uri.EscapeDataString($"displayName eq '{name.Replace("'", "''", StringComparison.Ordinal)}'");
        await foreach (var app in graph.ListAsync($"{Apps}?$filter={filter}&$select=id,displayName", beta: false, ct))
        {
            if (string.Equals(app["displayName"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("An application with this display name already exists. This workflow will not replace it.");
        }
    }

    private static JsonObject BuildApp(IntuneWin32Options options, IntuneWin32Package package)
    {
        var detection = options.DetectionType == "MSI"
            ? new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.win32LobAppProductCodeRule",
                ["ruleType"] = "detection",
                ["productCode"] = "{" + Guid.Parse(options.ProductCode).ToString("D").ToUpperInvariant() + "}",
                ["productVersionOperator"] = "notConfigured"
            }
            : new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.win32LobAppFileSystemRule",
                ["ruleType"] = "detection",
                ["path"] = options.DetectionPath,
                ["fileOrFolderName"] = options.DetectionName,
                ["operationType"] = "exists",
                ["operator"] = "notConfigured",
                ["check32BitOn64System"] = false
            };
        return new JsonObject
        {
            ["@odata.type"] = "#" + Cast,
            ["displayName"] = options.DisplayName,
            ["description"] = options.Description,
            ["publisher"] = options.Publisher,
            ["fileName"] = package.FileName,
            ["setupFilePath"] = package.SetupFile,
            ["installCommandLine"] = options.InstallCommand,
            ["uninstallCommandLine"] = options.UninstallCommand,
            ["allowedArchitectures"] = options.Architectures,
            ["minimumSupportedWindowsRelease"] = options.MinimumWindowsRelease,
            ["installExperience"] = new JsonObject
            {
                ["runAsAccount"] = options.RunAsAccount,
                ["deviceRestartBehavior"] = "suppress"
            },
            ["rules"] = new JsonArray(detection),
            ["returnCodes"] = new JsonArray(
                ReturnCode(0, "success"), ReturnCode(1707, "success"),
                ReturnCode(3010, "softReboot"), ReturnCode(1641, "hardReboot"), ReturnCode(1618, "retry"))
        };
    }

    private static JsonObject ReturnCode(int code, string type) => new() { ["returnCode"] = code, ["type"] = type };

    private async Task<JsonNode> WaitForFileStateAsync(string path, string stage, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            var file = await graph.GetAsync(path, beta: false, ct)
                ?? throw new IntuneGraphException("Graph returned an empty content-file response.");
            var state = file["uploadState"]?.GetValue<string>();
            if (string.Equals(state, stage + "Success", StringComparison.OrdinalIgnoreCase))
                return file;
            if (!string.Equals(state, stage + "Pending", StringComparison.OrdinalIgnoreCase))
                throw new IntuneGraphException($"Content processing failed or returned an unexpected state: {state ?? "(missing)"}.");
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
        throw new TimeoutException("Intune content processing did not finish in ten minutes.");
    }

    private async Task WaitForPublicationAsync(string appId, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 120; attempt++)
        {
            var app = await graph.GetAsync($"{Apps}/{appId}?$select=publishingState", beta: false, ct);
            var state = app?["publishingState"]?.GetValue<string>();
            if (string.Equals(state, "published", StringComparison.OrdinalIgnoreCase))
                return;
            if (state is null || state is not ("processing" or "notPublished"))
                throw new IntuneGraphException($"Unexpected application publishing state: {state ?? "(missing)"}.");
            await Task.Delay(TimeSpan.FromSeconds(5), ct);
        }
        throw new TimeoutException("Intune did not confirm publication within ten minutes.");
    }

    private async Task UploadBlocksAsync(Stream payload, long length, string filePath, StorageDestination destination,
        IProgress<string>? progress, CancellationToken ct)
    {
        var ids = new List<string>();
        var buffer = new byte[ChunkSize];
        long sent = 0;
        while (sent < length)
        {
            destination = await RenewIfNeededAsync(filePath, destination, ct);
            var count = (int)Math.Min(buffer.Length, length - sent);
            await payload.ReadExactlyAsync(buffer.AsMemory(0, count), ct);
            var id = Convert.ToBase64String(Encoding.ASCII.GetBytes(ids.Count.ToString("D8", CultureInfo.InvariantCulture)));
            ids.Add(id);
            using var content = new ByteArrayContent(buffer, 0, count);
            await PutStorageAsync(destination.Uri, "comp=block&blockid=" + Uri.EscapeDataString(id), content, ct);
            sent += count;
            progress?.Report($"Uploading encrypted content: {sent:N0} of {length:N0} bytes.");
        }
        destination = await RenewIfNeededAsync(filePath, destination, ct);
        var xml = new StringBuilder("<?xml version=\"1.0\" encoding=\"utf-8\"?><BlockList>");
        foreach (var id in ids) xml.Append("<Latest>").Append(id).Append("</Latest>");
        xml.Append("</BlockList>");
        using var list = new StringContent(xml.ToString(), Encoding.UTF8, "application/xml");
        await PutStorageAsync(destination.Uri, "comp=blocklist", list, ct);
    }

    private async Task<StorageDestination> RenewIfNeededAsync(string path, StorageDestination current, CancellationToken ct)
    {
        if (current.Expires > DateTimeOffset.UtcNow.AddMinutes(5))
            return current;
        await graph.PostAsync(path + "/renewUpload", null, beta: false, ct);
        var renewed = ReadDestination(await WaitForFileStateAsync(path, "azureStorageUriRenewal", ct));
        if (!renewed.Uri.Host.Equals(current.Uri.Host, StringComparison.OrdinalIgnoreCase)
            || !renewed.Uri.AbsolutePath.Equals(current.Uri.AbsolutePath, StringComparison.Ordinal))
            throw new IntuneGraphException("Renewed upload storage points to a different blob.");
        if (renewed.Expires <= DateTimeOffset.UtcNow.AddSeconds(30))
            throw new IntuneGraphException("The renewed upload authorization expires too soon.");
        return renewed;
    }

    private static StorageDestination ReadDestination(JsonNode file)
    {
        var value = file["azureStorageUri"]?.GetValue<string>();
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort
            || !string.IsNullOrEmpty(uri.UserInfo) || !string.IsNullOrEmpty(uri.Fragment)
            || !uri.Host.EndsWith(".blob.core.windows.net", StringComparison.OrdinalIgnoreCase)
            || uri.Host.Length <= ".blob.core.windows.net".Length
            || string.IsNullOrEmpty(uri.Query))
            throw new IntuneGraphException("Intune returned an untrusted upload-storage URL.");
        if (!DateTimeOffset.TryParse(file["azureStorageUriExpirationDateTime"]?.GetValue<string>(),
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var expires)
            || expires <= DateTimeOffset.UtcNow)
            throw new IntuneGraphException("Intune returned a missing or expired upload authorization.");
        return new(uri, expires);
    }

    private async Task PutStorageAsync(Uri sas, string query, HttpContent content, CancellationToken ct)
    {
        var builder = new UriBuilder(sas) { Query = sas.Query.TrimStart('?') + "&" + query };
        using var request = new HttpRequestMessage(HttpMethod.Put, builder.Uri) { Content = content };
        request.Headers.TryAddWithoutValidation("x-ms-version", "2021-12-02");
        try
        {
            using var response = await storage.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
                throw new IntuneGraphException($"Encrypted-content upload failed (HTTP {(int)response.StatusCode}).");
        }
        catch (HttpRequestException ex)
        {
            throw new IntuneGraphException("Encrypted-content upload failed: " + ex.GetType().Name);
        }
    }

    private static string SafeId(JsonNode? node, string description)
    {
        var id = node?.GetValue<string>();
        if (string.IsNullOrWhiteSpace(id) || !Regex.IsMatch(id, @"^[A-Za-z0-9-]{1,128}$",
                RegexOptions.CultureInvariant, TimeSpan.FromSeconds(1)))
            throw new IntuneGraphException($"Graph returned an invalid {description} identifier.");
        return id;
    }

    private sealed record StorageDestination(Uri Uri, DateTimeOffset Expires);
}
