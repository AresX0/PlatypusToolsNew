using System.Text;
using System.Text.RegularExpressions;

namespace PlatypusTools.Core.Services.AgentDefense;

public enum ExposureKind { Secret, ArtexArtifact }

public sealed record ExposureFinding(
    ExposureKind Kind, string Rule, string Severity, string FilePath, int Line, string RedactedPreview, string Recommendation);

public sealed record ExposureScanResult(
    string Root, int FilesScanned, int FilesSkipped, bool Truncated, IReadOnlyList<ExposureFinding> Findings);

public sealed class ExposureScanOptions
{
    public long MaxFileBytes { get; set; } = 5 * 1024 * 1024;
    public int MaxFiles { get; set; } = 200_000;
    public int MaxFindings { get; set; } = 5_000;
    public bool IncludeArtexArtifacts { get; set; } = true;
    public ISet<string> ExcludedDirectories { get; set; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "node_modules", "bin", "obj", ".vs", "packages", "objects", "__pycache__", ".venv", "venv", "dist", "TestResults" };
}

/// <summary>
/// Offline scanner for exposed secrets (the material ARTEX harvests from repos to reach Key Vault in minutes)
/// and for ARTEX host/forensic artefacts reported by incident responders. Never transmits or displays full secrets.
/// </summary>
public static class ExposureScanner
{
    private const int MaxLineLength = 20_000;
    private static readonly TimeSpan RegexTimeout = TimeSpan.FromMilliseconds(200);

    private static Regex R(string pattern, bool ignoreCase = false) =>
        new(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : 0), RegexTimeout);

    private const string RotateEntra = "Treat as compromised: rotate/remove the credential in Entra ID, check sign-in logs for AADSTS7000215/7000222 and successful use, then migrate to managed identity or federated credentials.";
    private const string RotateGeneric = "Treat as compromised: revoke/rotate at the provider, purge from Git history, enable GitHub secret scanning push protection.";

    private static readonly (string Rule, string Severity, Regex Pattern, string Recommendation)[] SecretRules =
    [
        ("Entra ID client secret", "Critical", R(@"(?<![A-Za-z0-9_~.\-])[A-Za-z0-9_~.\-]{3}\dQ~[A-Za-z0-9_~.\-]{31,34}(?![A-Za-z0-9_~.\-])"), RotateEntra),
        ("Client secret assignment", "High", R(@"client[_\-]?secret[""']?\s*[:=]\s*[""'][^""'\s]{16,}[""']", true), RotateEntra),
        ("Azure Storage account key", "Critical", R(@"AccountKey=[A-Za-z0-9+/]{86}==", true), "Rotate the storage key, prefer Entra RBAC + managed identity and disable shared key access."),
        ("Azure SAS token", "High", R(@"[?&]sig=[A-Za-z0-9%/+]{40,}", true), "Revoke via stored access policy or key rotation; use user-delegation SAS with short expiry."),
        ("Azure Service Bus / Event Hub key", "High", R(@"SharedAccessKey=[A-Za-z0-9+/]{43}=", true), "Regenerate the shared access key; use managed identity."),
        ("Connection string with password", "High", R(@"(Password|Pwd)\s*=\s*[^;""'\s]{6,}\s*;", true), "Move to Key Vault / managed identity; rotate the database password."),
        ("Azure AI / OpenAI key assignment", "Critical", R(@"(openai|cognitive|ai[_\-]?services|azure[_\-]?ai|foundry)[A-Za-z0-9_\-]*(api[_\-]?key|key)[""']?\s*[:=]\s*[""']?[a-f0-9]{32}\b", true), "Regenerate the AI resource key; ARTEX specifically hunts AI inference keys. Use Entra auth to AI services."),
        ("Azure DevOps PAT", "Critical", R(@"(?<![A-Za-z0-9])[A-Za-z0-9]{76}AZDO[A-Za-z0-9]{4}(?![A-Za-z0-9])"), "Revoke the PAT in Azure DevOps and review audit for PAT use."),
        ("GitHub token", "Critical", R(@"(ghp|gho|ghu|ghs|ghr)_[A-Za-z0-9]{36}|github_pat_[A-Za-z0-9_]{60,}"), RotateGeneric),
        ("OpenAI API key", "Critical", R(@"sk-(proj|svcacct|admin)-[A-Za-z0-9_\-]{20,}"), RotateGeneric),
        ("Anthropic API key", "Critical", R(@"sk-ant-(api|admin)\d{2}-[A-Za-z0-9_\-]{20,}"), RotateGeneric),
        ("Google API key", "High", R(@"AIza[0-9A-Za-z_\-]{35}"), RotateGeneric),
        ("AWS access key", "High", R(@"(?<![A-Z0-9])(AKIA|ASIA)[A-Z0-9]{16}(?![A-Z0-9])"), RotateGeneric),
        ("Slack token", "Medium", R(@"xox[abprs]-[A-Za-z0-9\-]{10,}"), RotateGeneric),
        ("Private key", "Critical", R(@"-----BEGIN (RSA |EC |DSA |OPENSSH |ENCRYPTED )?PRIVATE KEY-----"), "Replace the key pair, remove from source and store in Key Vault / HSM."),
    ];

    private const string ArtexRec = "Investigate and correlate this indicator; if compromise is confirmed, preserve evidence and follow the incident response plan.";

    private static readonly (string Rule, string Severity, Regex Pattern)[] ArtifactContentRules =
    [
        ("ARTEX-tagged SQL payload", "High", R(@"artex'\s*(union|/\*\*/)", true)),
        ("ARTEX task folder path", "High", R(@"/opt/artex/|tasks?/\d+/i\d{3,5}/", true)),
        ("ARTEX disposable branch", "High", R(@"artex-wtest-\d+", true)),
        ("ARTEX console / self-update string", "High", R(@"autonomous pentest console|artex-selfupdate|artex-enrich/\d", true)),
        ("Agent placeholder email", "Medium", R(@"[A-Za-z0-9._%+\-]*artex\d+@example\.com|\b\d{2,}@example\.invalid", true)),
    ];

    private static readonly Regex ArtifactFileName = R(@"(^|_)i\d{3,5}\.(asp|aspx|php|jsp|jspx|sh|py|ps1|js|cmd|bat)$", true);
    private static readonly Regex ArtifactDirectory = R(@"[\\/](artex)([\\/]|$)|[\\/]tasks?[\\/]\d+[\\/]i\d{3,5}([\\/]|$)", true);

    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".pdb", ".zip", ".7z", ".gz", ".tar", ".png", ".jpg", ".jpeg", ".gif", ".ico", ".bmp", ".webp",
        ".mp4", ".mp3", ".wav", ".pdf", ".docx", ".xlsx", ".pptx", ".msi", ".nupkg", ".woff", ".woff2", ".ttf", ".so", ".dylib",
        ".class", ".jar", ".pyc", ".intunewin", ".cab", ".iso", ".vhd", ".vhdx", ".db", ".sqlite"
    };

    public static ExposureScanResult Scan(string root, ExposureScanOptions? options = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        options ??= new ExposureScanOptions();
        var rootInfo = new DirectoryInfo(Path.GetFullPath(root));
        if (!rootInfo.Exists) throw new DirectoryNotFoundException("Folder not found: " + root);

        var findings = new List<ExposureFinding>();
        int scanned = 0, skipped = 0;
        var truncated = false;
        var stack = new Stack<DirectoryInfo>();
        stack.Push(rootInfo);

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = stack.Pop();

            if (options.IncludeArtexArtifacts && dir != rootInfo && ArtifactDirectory.IsMatch(dir.FullName))
                Add(findings, options, new(ExposureKind.ArtexArtifact, "ARTEX working directory", "High", dir.FullName, 0, dir.Name, ArtexRec));

            IEnumerable<FileSystemInfo> entries;
            try { entries = dir.EnumerateFileSystemInfos(); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException) { skipped++; continue; }

            foreach (var entry in entries)
            {
                ct.ThrowIfCancellationRequested();
                // Never follow junctions/symlinks: avoids loops and scanning outside the chosen root.
                if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint)) { skipped++; continue; }

                if (entry is DirectoryInfo sub)
                {
                    if (!options.ExcludedDirectories.Contains(sub.Name)) stack.Push(sub);
                    continue;
                }
                if (entry is not FileInfo file) continue;

                if (scanned >= options.MaxFiles || findings.Count >= options.MaxFindings) { truncated = true; stack.Clear(); break; }

                if (options.IncludeArtexArtifacts && ArtifactFileName.IsMatch(file.Name))
                    Add(findings, options, new(ExposureKind.ArtexArtifact, "ARTEX intent-numbered file (i<n>)", "Medium", file.FullName, 0, file.Name, ArtexRec));

                if (BinaryExtensions.Contains(file.Extension) || file.Length > options.MaxFileBytes || file.Length == 0) { skipped++; continue; }

                scanned++;
                if (scanned % 500 == 0) progress?.Report($"Scanned {scanned} files, {findings.Count} findings...");
                ScanFile(file.FullName, options, findings, ref skipped);
            }
        }

        progress?.Report($"Scan complete: {scanned} files, {findings.Count} findings.");
        return new(rootInfo.FullName, scanned, skipped, truncated, findings);
    }

    public static IReadOnlyList<ExposureFinding> ScanText(string text, string virtualPath = "(text)", ExposureScanOptions? options = null)
    {
        options ??= new ExposureScanOptions();
        var findings = new List<ExposureFinding>();
        using var reader = new StringReader(text);
        ScanLines(reader, virtualPath, options, findings);
        return findings;
    }

    private static void ScanFile(string path, ExposureScanOptions options, List<ExposureFinding> findings, ref int skipped)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var probe = new byte[Math.Min(8192, (int)Math.Min(stream.Length, 8192))];
            var read = stream.Read(probe, 0, probe.Length);
            var unicodeBom = read >= 2 && ((probe[0] == 0xff && probe[1] == 0xfe) ||
                                           (probe[0] == 0xfe && probe[1] == 0xff)) ||
                             read >= 4 && probe[0] == 0 && probe[1] == 0 && probe[2] == 0xfe && probe[3] == 0xff;
            if (!unicodeBom && Array.IndexOf(probe, (byte)0, 0, read) >= 0) { skipped++; return; }
            stream.Position = 0;
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            ScanLines(reader, path, options, findings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { skipped++; }
    }

    private static void ScanLines(TextReader reader, string path, ExposureScanOptions options, List<ExposureFinding> findings)
    {
        string? line;
        var lineNo = 0;
        while ((line = reader.ReadLine()) is not null)
        {
            lineNo++;
            if (findings.Count >= options.MaxFindings) return;
            if (line.Length > MaxLineLength) line = line[..MaxLineLength];

            foreach (var (rule, severity, pattern, rec) in SecretRules)
            {
                var m = SafeMatch(pattern, line);
                if (m is { Success: true })
                    Add(findings, options, new(ExposureKind.Secret, rule, severity, path, lineNo, RedactMatch(line, m), rec));
            }

            if (!options.IncludeArtexArtifacts) continue;
            foreach (var (rule, severity, pattern) in ArtifactContentRules)
            {
                var m = SafeMatch(pattern, line);
                if (m is { Success: true })
                    Add(findings, options, new(ExposureKind.ArtexArtifact, rule, severity, path, lineNo, Snippet(line, m), ArtexRec));
            }
        }
    }

    private static Match? SafeMatch(Regex regex, string input)
    {
        try { return regex.Match(input); }
        catch (RegexMatchTimeoutException ex) { throw new InvalidDataException("A scanner pattern timed out; the scan is incomplete.", ex); }
    }

    private static void Add(List<ExposureFinding> findings, ExposureScanOptions options, ExposureFinding finding)
    {
        if (findings.Count < options.MaxFindings) findings.Add(finding);
    }

    /// <summary>Omits source context so adjacent credentials cannot appear in reports.</summary>
    public static string RedactMatch(string line, Match m)
    {
        return $"[REDACTED: {m.Length} characters]";
    }

    private static string Snippet(string line, Match m)
    {
        return AgentTrafficAnalyzer.Redact(m.Value).Trim();
    }

    public static string ToCsv(ExposureScanResult result)
    {
        var sb = new StringBuilder("Kind,Rule,Severity,File,Line,Preview,Recommendation\r\n");
        foreach (var f in result.Findings)
            sb.Append(string.Join(',',
                AgentTrafficAnalyzer.Csv(f.Kind.ToString()), AgentTrafficAnalyzer.Csv(f.Rule), AgentTrafficAnalyzer.Csv(f.Severity),
                AgentTrafficAnalyzer.Csv(f.FilePath), f.Line.ToString(System.Globalization.CultureInfo.InvariantCulture),
                AgentTrafficAnalyzer.Csv(f.RedactedPreview), AgentTrafficAnalyzer.Csv(f.Recommendation))).Append("\r\n");
        return sb.ToString();
    }
}
