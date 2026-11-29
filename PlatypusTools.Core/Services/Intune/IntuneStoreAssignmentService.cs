using System.Text.Json;
using System.Text.Json.Nodes;

namespace PlatypusTools.Core.Services.Intune;

public sealed record IntuneStoreAssignmentRow(
    int Index, string PackageName, string GroupReference, string Intent, string LicenseType,
    string? AppId, string? AppType, string? AppDescription, string? GroupId, string? GroupName,
    string Status, string Detail);

public sealed record IntuneStoreAssignmentPreview(string TenantId, IReadOnlyList<IntuneStoreAssignmentRow> Rows);

public sealed class IntuneAssignmentException(string message, IReadOnlyList<int> appliedRows, Exception innerException)
    : Exception(message, innerException)
{
    public IReadOnlyList<int> AppliedRows { get; } = appliedRows;
}

public sealed class IntuneStoreAssignmentService(IntuneGraphClient graph)
{
    private const string Apps = "deviceAppManagement/mobileApps";

    public async Task<IntuneStoreAssignmentPreview> PreviewAsync(
        string tenantId, string manifestPath, string groupMappings, CancellationToken ct = default)
    {
        if (!Guid.TryParse(tenantId, out _))
            throw new ArgumentException("Enter the specific tenant ID as a GUID.");
        var mappings = ParseMappings(groupMappings);
        var info = new FileInfo(manifestPath);
        if (!info.Exists || info.Length is <= 0 or > 2 * 1024 * 1024)
            throw new ArgumentException("Choose a nonempty assignment JSON file of at most 2 MiB.");
        var text = await File.ReadAllTextAsync(manifestPath, ct);
        var entries = JsonSerializer.Deserialize<List<StoreInput>>(text, new JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        }) ?? throw new InvalidDataException("The assignment manifest must be a JSON array.");
        if (entries.Count is 0 or > 1000)
            throw new InvalidDataException("The assignment manifest must contain between 1 and 1,000 entries.");

        var appCache = new Dictionary<string, IReadOnlyList<JsonNode>>(StringComparer.OrdinalIgnoreCase);
        var groupCache = new Dictionary<string, JsonNode?>(StringComparer.OrdinalIgnoreCase);
        var assignmentCache = new Dictionary<string, IReadOnlyList<JsonNode>>(StringComparer.OrdinalIgnoreCase);
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var rows = new List<IntuneStoreAssignmentRow>();
        for (var index = 0; index < entries.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var input = entries[index] ?? throw new InvalidDataException($"Assignment {index + 1} is null.");
            var name = Uri.UnescapeDataString(input.PackageName?.Trim() ?? "");
            var groupReference = input.GroupIdToAdd?.Trim() ?? "";
            var intent = input.AssignmentType?.Trim().ToLowerInvariant() ?? "";
            var license = input.LicenseType?.Trim() ?? "User";
            string? appId = null, appType = null, appDescription = null, groupId = null, groupName = null;
            var status = "Blocked";
            string detail;

            if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(groupReference)
                || intent is not ("required" or "available" or "uninstall" or "availablewithoutenrollment")
                || !(license.Equals("User", StringComparison.OrdinalIgnoreCase)
                     || license.Equals("Device", StringComparison.OrdinalIgnoreCase)))
                detail = "Missing or unsupported package, group, intent, or license type.";
            else if (!Guid.TryParse(groupReference, out var groupGuid)
                     && (!mappings.TryGetValue(groupReference, out var mapped) || !Guid.TryParse(mapped, out groupGuid)))
                detail = "Map the symbolic group reference to a tenant group ID.";
            else
            {
                groupId = groupGuid.ToString("D");
                if (!appCache.TryGetValue(name, out var matches))
                {
                    matches = await FindAppsAsync(name, ct);
                    appCache[name] = matches;
                }
                if (matches.Count != 1)
                    detail = matches.Count == 0 ? "No application with this exact name was found." : "Multiple applications share this name; resolve the ambiguity.";
                else
                {
                    var app = matches[0];
                    appId = GraphId(app["id"], "application");
                    appType = app["@odata.type"]?.GetValue<string>() ?? "";
                    appDescription = app["description"]?.GetValue<string>();
                    if (!IsSupportedType(appType))
                        detail = "The existing application's type is not supported for assignment.";
                    else
                    {
                        if (!groupCache.TryGetValue(groupId, out var group))
                        {
                            try { group = await graph.GetAsync($"groups/{groupId}?$select=id,displayName", beta: false, ct); }
                            catch (IntuneGraphException ex) when (ex.StatusCode == 404) { group = null; }
                            groupCache[groupId] = group;
                        }
                        if (group is null || !string.Equals(GraphId(group["id"], "group"), groupId, StringComparison.OrdinalIgnoreCase))
                            detail = "The mapped group was not found in the selected tenant.";
                        else
                        {
                            groupName = group["displayName"]?.GetValue<string>() ?? groupId;
                            if (!keys.Add(appId + "/" + groupId))
                                detail = "The manifest contains multiple rows for this application and group.";
                            else
                            {
                                if (!assignmentCache.TryGetValue(appId, out var assignments))
                                {
                                    assignments = await ReadAssignmentsAsync(appId, ct);
                                    assignmentCache[appId] = assignments;
                                }
                                (status, detail) = AssignmentStatus(assignments, groupId, intent);
                            }
                        }
                    }
                }
            }
            rows.Add(new(index + 1, name, groupReference, intent, license, appId, appType, appDescription,
                groupId, groupName, status, detail));
        }
        return new(tenantId, rows.AsReadOnly());
    }

    public async Task<IReadOnlyList<int>> ApplyAsync(
        IntuneStoreAssignmentPreview preview, IReadOnlyList<int> selectedRows, bool confirmed, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(preview);
        if (!confirmed)
            throw new InvalidOperationException("Explicit confirmation is required before changing assignments.");
        if (selectedRows.Count == 0 || selectedRows.Distinct().Count() != selectedRows.Count)
            throw new ArgumentException("Select at least one distinct assignment.");
        var selected = selectedRows.Select(index => preview.Rows.SingleOrDefault(row => row.Index == index)
            ?? throw new ArgumentException($"Preview row {index} does not exist.")).ToList();
        if (selected.Any(row => row.Status != "Ready" || row.AppId is null || row.GroupId is null || row.AppType is null))
            throw new InvalidOperationException("Only ready preview rows can be applied.");

        var assignments = new Dictionary<string, IReadOnlyList<JsonNode>>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in selected)
        {
            var app = await graph.GetAsync($"{Apps}/{row.AppId}", beta: true, ct);
            var group = await graph.GetAsync($"groups/{row.GroupId}?$select=id,displayName", beta: false, ct);
            if (app is null || group is null
                || !string.Equals(GraphId(app["id"], "application"), row.AppId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(app["displayName"]?.GetValue<string>(), row.PackageName, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(app["@odata.type"]?.GetValue<string>(), row.AppType, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(app["description"]?.GetValue<string>(), row.AppDescription, StringComparison.Ordinal)
                || !string.Equals(GraphId(group["id"], "group"), row.GroupId, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(group["displayName"]?.GetValue<string>() ?? row.GroupId, row.GroupName, StringComparison.Ordinal))
                throw new InvalidOperationException($"Preview row {row.Index} changed; preview the assignments again.");
            if (!assignments.TryGetValue(row.AppId!, out var current))
            {
                current = await ReadAssignmentsAsync(row.AppId!, ct);
                assignments[row.AppId!] = current;
            }
            if (AssignmentStatus(current, row.GroupId!, row.Intent).Status != "Ready")
                throw new InvalidOperationException($"Assignments for preview row {row.Index} changed; preview again.");
        }

        var applied = new List<int>();
        try
        {
            foreach (var row in selected)
            {
                var payload = new JsonObject
                {
                    ["@odata.type"] = "#microsoft.graph.mobileAppAssignment",
                    ["intent"] = row.Intent == "availablewithoutenrollment" ? "availableWithoutEnrollment" : row.Intent,
                    ["target"] = new JsonObject
                    {
                        ["@odata.type"] = "#microsoft.graph.groupAssignmentTarget",
                        ["groupId"] = row.GroupId
                    }
                };
                var settings = BuildSettings(row.AppType!, row.LicenseType);
                if (settings is not null) payload["settings"] = settings;
                await graph.PostAsync($"{Apps}/{row.AppId}/assignments", payload, beta: true, ct);
                applied.Add(row.Index);
            }
            return applied.AsReadOnly();
        }
        catch (Exception ex)
        {
            throw new IntuneAssignmentException(
                $"Assignment operation stopped after {applied.Count} confirmed change(s). " +
                "The last request may also have succeeded; inspect the tenant before retrying. " + ex.Message,
                applied.AsReadOnly(), ex);
        }
    }

    private async Task<IReadOnlyList<JsonNode>> FindAppsAsync(string name, CancellationToken ct)
    {
        var filter = Uri.EscapeDataString($"displayName eq '{name.Replace("'", "''", StringComparison.Ordinal)}'");
        var apps = new List<JsonNode>();
        await foreach (var app in graph.ListAsync($"{Apps}?$filter={filter}", beta: true, ct))
            if (string.Equals(app["displayName"]?.GetValue<string>(), name, StringComparison.OrdinalIgnoreCase))
                apps.Add(app);
        return apps;
    }

    private async Task<IReadOnlyList<JsonNode>> ReadAssignmentsAsync(string appId, CancellationToken ct)
    {
        var assignments = new List<JsonNode>();
        await foreach (var assignment in graph.ListAsync($"{Apps}/{appId}/assignments", beta: true, ct))
            assignments.Add(assignment);
        return assignments;
    }

    private static (string Status, string Detail) AssignmentStatus(IReadOnlyList<JsonNode> assignments, string groupId, string intent)
    {
        var existing = assignments.Where(assignment =>
            string.Equals(assignment["target"]?["groupId"]?.GetValue<string>(), groupId, StringComparison.OrdinalIgnoreCase)).ToList();
        if (existing.Count == 0) return ("Ready", "Adds a direct assignment; existing assignments are preserved.");
        if (existing.Count == 1
            && string.Equals(existing[0]["target"]?["@odata.type"]?.GetValue<string>(),
                "#microsoft.graph.groupAssignmentTarget", StringComparison.OrdinalIgnoreCase)
            && string.IsNullOrEmpty(existing[0]["target"]?["deviceAndAppManagementAssignmentFilterId"]?.GetValue<string>())
            && string.Equals(existing[0]["intent"]?.GetValue<string>(), intent, StringComparison.OrdinalIgnoreCase))
            return ("Existing", "An assignment with this intent already exists; it will not be changed.");
        return ("Blocked", "An assignment for this group already exists with different intent, filtering, or exclusion.");
    }

    private static bool IsSupportedType(string type) =>
        type.Equals("#microsoft.graph.winGetApp", StringComparison.OrdinalIgnoreCase)
        || type.Equals("#microsoft.graph.microsoftStoreForBusinessApp", StringComparison.OrdinalIgnoreCase)
        || type.Equals("#microsoft.graph.win32LobApp", StringComparison.OrdinalIgnoreCase)
        || type.Equals("#microsoft.graph.windowsMicrosoftEdgeApp", StringComparison.OrdinalIgnoreCase)
        || type.Equals("#microsoft.graph.androidForWorkApp", StringComparison.OrdinalIgnoreCase)
        || type.Equals("#microsoft.graph.androidManagedStoreApp", StringComparison.OrdinalIgnoreCase);

    private static JsonObject? BuildSettings(string type, string license)
    {
        if (type.Equals("#microsoft.graph.microsoftStoreForBusinessApp", StringComparison.OrdinalIgnoreCase))
            return new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.microsoftStoreForBusinessAppAssignmentSettings",
                ["useDeviceContext"] = license.Equals("Device", StringComparison.OrdinalIgnoreCase)
            };
        if (type.Equals("#microsoft.graph.winGetApp", StringComparison.OrdinalIgnoreCase))
            return new JsonObject { ["@odata.type"] = "#microsoft.graph.winGetAppAssignmentSettings", ["notifications"] = "showAll" };
        if (type.Equals("#microsoft.graph.win32LobApp", StringComparison.OrdinalIgnoreCase))
            return new JsonObject
            {
                ["@odata.type"] = "#microsoft.graph.win32LobAppAssignmentSettings",
                ["notifications"] = "showAll",
                ["deliveryOptimizationPriority"] = "notConfigured"
            };
        return null;
    }

    private static Dictionary<string, string> ParseMappings(string text)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in (text ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || !Guid.TryParse(parts[1], out var id)
                || !result.TryAdd(parts[0], id.ToString("D")))
                throw new ArgumentException("Each group mapping must be a unique symbolic-name=group-GUID line.");
        }
        return result;
    }

    private static string GraphId(JsonNode? node, string description)
    {
        var value = node?.GetValue<string>();
        return Guid.TryParse(value, out var id) ? id.ToString("D")
            : throw new IntuneGraphException($"Graph returned an invalid {description} ID.");
    }

    private sealed class StoreInput
    {
        public string? PackageName { get; set; }
        public string? GroupIdToAdd { get; set; }
        public string? AssignmentType { get; set; }
        public string? LicenseType { get; set; }
    }
}
