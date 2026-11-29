using System.Text;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;

namespace PlatypusTools.Core.Services;

public sealed record DecodedPolicy(string Location, string Xml);

public static class PolicyInspectionService
{
    private const long MaximumPolicyBytes = 10 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static IReadOnlyList<string> FindProfiles(string root, bool applicationControl)
    {
        var fullRoot = Path.GetFullPath(root);
        if (!Directory.Exists(fullRoot))
            throw new DirectoryNotFoundException("Choose an existing policy folder.");

        var candidates = applicationControl
            ? new[] { Path.Combine(fullRoot, "JSON", "DeviceConfiguration"), Path.Combine(fullRoot, "archive", "newPaw", "PAWCSM", "JSON", "DeviceConfiguration") }
            : new[] { Path.Combine(fullRoot, "JSON", "GlobalSecureAccess"), Path.Combine(fullRoot, "archive", "newPaw", "PAWCSM", "JSON", "GlobalSecureAccess") };
        var searchRoots = candidates.Where(Directory.Exists).ToArray();
        if (searchRoots.Length == 0) searchRoots = [fullRoot];

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint,
            IgnoreInaccessible = false
        };
        var files = new List<string>();
        foreach (var searchRoot in searchRoots)
        {
            foreach (var path in Directory.EnumerateFiles(searchRoot, "*", options))
            {
                var extension = Path.GetExtension(path);
                if (!extension.Equals(".json", StringComparison.OrdinalIgnoreCase)
                    && !(applicationControl && extension.Equals(".xml", StringComparison.OrdinalIgnoreCase)))
                    continue;
                var name = Path.GetFileName(path);
                if (applicationControl && !name.Contains("AppLocker", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains("WDAC", StringComparison.OrdinalIgnoreCase)
                    && !name.Contains("SiPolicy", StringComparison.OrdinalIgnoreCase))
                    continue;
                files.Add(path);
                if (files.Count > 10_000)
                    throw new InvalidOperationException("More than 10,000 policies found; choose a narrower folder.");
            }
        }
        return files.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyList<DecodedPolicy> DecodeApplicationPolicies(string path)
    {
        if (new FileInfo(path).Length > MaximumPolicyBytes)
            throw new InvalidDataException("Policy files must be no larger than 10 MiB.");

        var content = File.ReadAllText(path);
        var policies = new List<DecodedPolicy>();
        if (Path.GetExtension(path).Equals(".xml", StringComparison.OrdinalIgnoreCase))
        {
            if (!TryAddXml(content, Path.GetFileName(path), policies))
                throw new InvalidDataException("The selected XML does not contain an AppLocker or application-control policy.");
            return policies;
        }

        using var document = JsonDocument.Parse(content);
        Collect(document.RootElement, "$", policies);
        return policies;
    }

    private static void Collect(JsonElement element, string location, List<DecodedPolicy> result)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    Collect(property.Value, location + "." + property.Name, result);
                break;
            case JsonValueKind.Array:
                var index = 0;
                foreach (var item in element.EnumerateArray())
                    Collect(item, $"{location}[{index++}]", result);
                break;
            case JsonValueKind.String:
                var value = element.GetString();
                if (string.IsNullOrWhiteSpace(value)) break;
                if (value.TrimStart().StartsWith('<'))
                {
                    TryAddXml(value, location, result);
                    break;
                }
                if (value.Length < 16) break;
                try
                {
                    var decoded = StrictUtf8.GetString(Convert.FromBase64String(value));
                    if (decoded.TrimStart().StartsWith('<')) TryAddXml(decoded, location, result);
                }
                catch (FormatException) { }
                catch (DecoderFallbackException) { }
                break;
        }
    }

    private static bool TryAddXml(string text, string location, List<DecodedPolicy> result)
    {
        try
        {
            using var input = new StringReader(text);
            using var reader = XmlReader.Create(input, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = MaximumPolicyBytes
            });
            var document = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            var root = document.Root?.Name.LocalName;
            if (root is not ("RuleCollection" or "AppLockerPolicy" or "SiPolicy")) return false;
            result.Add(new DecodedPolicy(location, text));
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }
}
