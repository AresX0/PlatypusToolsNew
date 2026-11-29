using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Azure.Identity;
using Microsoft.Win32;
using PlatypusTools.Core.Services.AgentDefense;
using PlatypusTools.UI.Services;

namespace PlatypusTools.UI.ViewModels;

public sealed record AgentDefenseIocRow(string Indicator, string Type, string Context);

public sealed class AgentDefenseViewModel : BindableBase
{
    private CancellationTokenSource? _cancellation;
    private AgentTrafficReport? _trafficReport;
    private ExposureScanResult? _exposureResult;
    private bool _isBusy;
    private string _statusMessage = "Offline analysis only; the posture check separately requests read-only Microsoft Graph access.";
    private string _trafficLogPath = "";
    private string _trafficHoneyPaths = "/api/v0/internal/\n/debug/export\n/admin-legacy/";
    private string _trafficTrapPaths = "/api/v0/verify";
    private string _trafficCanaryTokens = "";
    private string _trafficSummary = "";
    private AgentSessionScore? _selectedSession;
    private string _exposureRoot = "";
    private bool _includeArtexArtifacts = true;
    private string _exposureSummary = "";
    private string _selectedTemplateKind = "Azure Front Door WAF policy (ARM JSON)";
    private string _templateHoneyPaths = "/api/v0/internal/\n/debug/export\n/admin-legacy/";
    private string _templateApiPrefix = "/api/";
    private int _templateRateLimit = 100;
    private int _templateScoreThreshold = 70;
    private string _templateSinkholeUrl = "";
    private string _templateSyntheticBackendUrl = "https://decoy-backend.invalid";
    private string _templateOutput = "";
    private HuntingQuery? _selectedQuery;
    private string _containmentAppId = "";
    private string _containmentUpn = "";
    private string _containmentIps = "";
    private int _containmentLookbackDays = 30;
    private string _containmentOutput = "";
    private PostureFinding? _selectedFinding;
    private string _postureSummary = "Review the requested permissions, then run the read-only posture check.";
    private GuidanceLink? _selectedGuidance;

    public AgentDefenseViewModel()
    {
        SelectedQuery = HuntingQueries.FirstOrDefault();
        CancelCommand = new RelayCommand(_ => _cancellation?.Cancel());
        BrowseTrafficLogCommand = new RelayCommand(_ => BrowseTrafficLog());
        AnalyzeTrafficCommand = new AsyncRelayCommand(AnalyzeTrafficAsync);
        ExportTrafficCommand = new RelayCommand(_ => ExportTraffic());
        BrowseExposureRootCommand = new RelayCommand(_ => BrowseExposureRoot());
        ScanExposureCommand = new AsyncRelayCommand(ScanExposureAsync);
        ExportExposureCommand = new RelayCommand(_ => ExportExposure());
        GenerateTemplateCommand = new RelayCommand(_ => GenerateTemplate());
        CopyTemplateCommand = new RelayCommand(_ => CopyText(TemplateOutput));
        SaveTemplateCommand = new RelayCommand(_ => SaveTemplate());
        CopyQueryCommand = new RelayCommand(_ => CopyText(SelectedQuery?.Kql.Trim() ?? ""));
        ExportIocsCommand = new RelayCommand(_ => ExportIocs());
        GeneratePlaybookCommand = new RelayCommand(_ => GeneratePlaybook());
        CopyPlaybookCommand = new RelayCommand(_ => CopyText(ContainmentOutput));
        SavePlaybookCommand = new RelayCommand(_ => SaveText(ContainmentOutput, "agent-containment.ps1", "PowerShell script|*.ps1"));
        RunPostureCommand = new AsyncRelayCommand(RunPostureAsync);
        ExportPostureCommand = new RelayCommand(_ => ExportPosture());
        OpenFindingDocCommand = new RelayCommand(_ => OpenLink(SelectedFinding?.DocUrl));
        OpenGuidanceCommand = new RelayCommand(_ => OpenLink(SelectedGuidance?.Url));
        OpenRecommendationCommand = new RelayCommand(parameter => OpenLink(parameter as string));
        OpenThreatSourceCommand = new RelayCommand(_ => OpenLink(AgentDefenseCatalog.ThreatReportUrl));
        OpenIncidentSourceCommand = new RelayCommand(_ => OpenLink(AgentDefenseCatalog.IncidentReportUrl));
    }

    public bool IsBusy { get => _isBusy; private set => SetProperty(ref _isBusy, value); }
    public string StatusMessage { get => _statusMessage; private set => SetProperty(ref _statusMessage, value); }
    public string TrafficLogPath { get => _trafficLogPath; set => SetProperty(ref _trafficLogPath, value); }
    public string TrafficHoneyPaths { get => _trafficHoneyPaths; set => SetProperty(ref _trafficHoneyPaths, value); }
    public string TrafficTrapPaths { get => _trafficTrapPaths; set => SetProperty(ref _trafficTrapPaths, value); }
    public string TrafficCanaryTokens { get => _trafficCanaryTokens; set => SetProperty(ref _trafficCanaryTokens, value); }
    public string TrafficSummary { get => _trafficSummary; private set => SetProperty(ref _trafficSummary, value); }
    public AgentSessionScore? SelectedSession { get => _selectedSession; set => SetProperty(ref _selectedSession, value); }
    public ObservableCollection<AgentSessionScore> Sessions { get; } = [];
    public string ExposureRoot { get => _exposureRoot; set => SetProperty(ref _exposureRoot, value); }
    public bool IncludeArtexArtifacts { get => _includeArtexArtifacts; set => SetProperty(ref _includeArtexArtifacts, value); }
    public string ExposureSummary { get => _exposureSummary; private set => SetProperty(ref _exposureSummary, value); }
    public ObservableCollection<ExposureFinding> ExposureFindings { get; } = [];
    public string[] TemplateKinds { get; } =
    [
        "Azure Front Door WAF policy (ARM JSON)", "Application Gateway WAF policy (ARM JSON)",
        "API Management policy (XML)", "ModSecurity / OWASP CRS rules",
        "Microsoft Sentinel analytics rules (ARM JSON)"
    ];
    public string SelectedTemplateKind { get => _selectedTemplateKind; set => SetProperty(ref _selectedTemplateKind, value); }
    public string TemplateHoneyPaths { get => _templateHoneyPaths; set => SetProperty(ref _templateHoneyPaths, value); }
    public string TemplateApiPrefix { get => _templateApiPrefix; set => SetProperty(ref _templateApiPrefix, value); }
    public int TemplateRateLimit { get => _templateRateLimit; set => SetProperty(ref _templateRateLimit, value); }
    public int TemplateScoreThreshold { get => _templateScoreThreshold; set => SetProperty(ref _templateScoreThreshold, value); }
    public string TemplateSinkholeUrl { get => _templateSinkholeUrl; set => SetProperty(ref _templateSinkholeUrl, value); }
    public string TemplateSyntheticBackendUrl { get => _templateSyntheticBackendUrl; set => SetProperty(ref _templateSyntheticBackendUrl, value); }
    public string TemplateOutput { get => _templateOutput; private set => SetProperty(ref _templateOutput, value); }
    public IReadOnlyList<HuntingQuery> HuntingQueries => AgentDefenseCatalog.HuntingQueries;
    public IReadOnlyList<AgentDefenseIocRow> Iocs { get; } = AgentDefenseCatalog.HistoricalIocs
        .Select(i => new AgentDefenseIocRow(i.Indicator, i.Type, i.Context)).ToList();
    public HuntingQuery? SelectedQuery { get => _selectedQuery; set => SetProperty(ref _selectedQuery, value); }
    public string ContainmentAppId { get => _containmentAppId; set => SetProperty(ref _containmentAppId, value); }
    public string ContainmentUpn { get => _containmentUpn; set => SetProperty(ref _containmentUpn, value); }
    public string ContainmentIps { get => _containmentIps; set => SetProperty(ref _containmentIps, value); }
    public int ContainmentLookbackDays { get => _containmentLookbackDays; set => SetProperty(ref _containmentLookbackDays, value); }
    public string ContainmentOutput { get => _containmentOutput; private set => SetProperty(ref _containmentOutput, value); }
    public IReadOnlyList<string> ContainmentPrinciples => AgentDefenseCatalog.ContainmentPrinciples;
    public ObservableCollection<PostureFinding> PostureFindings { get; } = [];
    public PostureFinding? SelectedFinding { get => _selectedFinding; set => SetProperty(ref _selectedFinding, value); }
    public string PostureSummary { get => _postureSummary; private set => SetProperty(ref _postureSummary, value); }
    public IReadOnlyList<GuidanceLink> Guidance => AgentDefenseCatalog.Guidance;
    public IReadOnlyList<GuidanceLink> PublicRecommendations => AgentDefenseCatalog.PublicRecommendations;
    public GuidanceLink? SelectedGuidance { get => _selectedGuidance; set => SetProperty(ref _selectedGuidance, value); }
    public IReadOnlyList<EscalationTier> EscalationLadder => AgentDefenseCatalog.EscalationLadder;
    public IReadOnlyList<string> Guardrails => AgentDefenseCatalog.Guardrails;
    public IReadOnlyList<string> ArtexBehaviours => AgentDefenseCatalog.ArtexBehaviours;

    public ICommand CancelCommand { get; }
    public ICommand BrowseTrafficLogCommand { get; }
    public ICommand AnalyzeTrafficCommand { get; }
    public ICommand ExportTrafficCommand { get; }
    public ICommand BrowseExposureRootCommand { get; }
    public ICommand ScanExposureCommand { get; }
    public ICommand ExportExposureCommand { get; }
    public ICommand GenerateTemplateCommand { get; }
    public ICommand CopyTemplateCommand { get; }
    public ICommand SaveTemplateCommand { get; }
    public ICommand CopyQueryCommand { get; }
    public ICommand ExportIocsCommand { get; }
    public ICommand GeneratePlaybookCommand { get; }
    public ICommand CopyPlaybookCommand { get; }
    public ICommand SavePlaybookCommand { get; }
    public ICommand RunPostureCommand { get; }
    public ICommand ExportPostureCommand { get; }
    public ICommand OpenFindingDocCommand { get; }
    public ICommand OpenGuidanceCommand { get; }
    public ICommand OpenRecommendationCommand { get; }
    public ICommand OpenThreatSourceCommand { get; }
    public ICommand OpenIncidentSourceCommand { get; }

    private static List<string> Lines(string text) =>
        text.Split(['\r', '\n', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private void BrowseTrafficLog()
    {
        var dialog = new OpenFileDialog { Title = "Select web/WAF/API log", Filter = "Log files|*.log;*.txt;*.csv;*.json;*.jsonl|All files|*.*" };
        if (dialog.ShowDialog() == true) TrafficLogPath = dialog.FileName;
    }

    private async Task AnalyzeTrafficAsync()
    {
        if (!File.Exists(TrafficLogPath)) { StatusMessage = "Choose a log file first."; return; }
        var options = new AgentTrafficOptions
        {
            HoneyPaths = Lines(TrafficHoneyPaths), InstructionTrapPaths = Lines(TrafficTrapPaths),
            CanaryTokens = Lines(TrafficCanaryTokens)
        };
        var path = TrafficLogPath;
        await RunAsync("Analyzing traffic", async ct =>
        {
            _trafficReport = null;
            Sessions.Clear();
            TrafficSummary = "Analysis in progress.";
            var report = await Task.Run(() => AgentTrafficAnalyzer.AnalyzeFile(path, options, ct), ct);
            _trafficReport = report;
            foreach (var session in report.Sessions) Sessions.Add(session);
            SelectedSession = Sessions.FirstOrDefault();
            TrafficSummary = $"{report.RecordsParsed:N0} records parsed, {report.RecordsSkipped:N0} skipped" +
                $"{(report.Truncated ? " (truncated)" : "")}; {report.Sessions.Count} clients scored, " +
                $"{report.Sessions.Count(s => s.Tier >= 4)} at tier 4+." +
                (report.SecFetchModeAvailable ? "" : " Sec-Fetch-Mode not logged.");
            return TrafficSummary;
        });
    }

    private void ExportTraffic()
    {
        if (_trafficReport is null) { StatusMessage = "Run an analysis first."; return; }
        SaveText(AgentTrafficAnalyzer.ToCsv(_trafficReport), "agent-traffic-report.csv", "CSV|*.csv");
    }

    private void BrowseExposureRoot()
    {
        var dialog = new OpenFolderDialog { Title = "Select repository, share or build folder to scan" };
        if (dialog.ShowDialog() == true) ExposureRoot = dialog.FolderName;
    }

    private async Task ScanExposureAsync()
    {
        if (!Directory.Exists(ExposureRoot)) { StatusMessage = "Choose a folder first."; return; }
        var root = ExposureRoot;
        var options = new ExposureScanOptions { IncludeArtexArtifacts = IncludeArtexArtifacts };
        await RunAsync("Scanning for exposed secrets", async ct =>
        {
            _exposureResult = null;
            ExposureFindings.Clear();
            ExposureSummary = "Scan in progress.";
            var progress = new Progress<string>(message => StatusMessage = message);
            var result = await Task.Run(() => ExposureScanner.Scan(root, options, progress, ct), ct);
            _exposureResult = result;
            foreach (var finding in result.Findings) ExposureFindings.Add(finding);
            ExposureSummary = $"{result.FilesScanned:N0} files scanned, {result.FilesSkipped:N0} skipped" +
                $"{(result.Truncated ? " (limit reached)" : "")}; {result.Findings.Count} findings. " +
                "Pattern matching is not a guarantee that no secrets remain.";
            return ExposureSummary;
        });
    }

    private void ExportExposure()
    {
        if (_exposureResult is null) { StatusMessage = "Run a scan first."; return; }
        SaveText(ExposureScanner.ToCsv(_exposureResult), "exposure-scan.csv", "CSV|*.csv");
    }

    private void GenerateTemplate()
    {
        try
        {
            var options = new AgentDefenseTemplateOptions
            {
                HoneyPaths = Lines(TemplateHoneyPaths), ApiPathPrefix = TemplateApiPrefix.Trim(),
                RateLimitPerMinute = TemplateRateLimit, AgentScoreThreshold = TemplateScoreThreshold,
                SinkholeUrl = string.IsNullOrWhiteSpace(TemplateSinkholeUrl) ? null : TemplateSinkholeUrl.Trim(),
                SyntheticBackendUrl = TemplateSyntheticBackendUrl.Trim()
            };
            TemplateOutput = Array.IndexOf(TemplateKinds, SelectedTemplateKind) switch
            {
                0 => AgentDefenseTemplateGenerator.AzureFrontDoorWafPolicy(options),
                1 => AgentDefenseTemplateGenerator.ApplicationGatewayWafPolicy(options),
                2 => AgentDefenseTemplateGenerator.ApiManagementPolicy(options),
                3 => AgentDefenseTemplateGenerator.ModSecurityRules(options),
                4 => AgentDefenseResponseGenerator.SentinelAnalyticsRulesTemplate(AgentDefenseCatalog.HuntingQueries),
                _ => throw new ArgumentException("Select a template.")
            };
            StatusMessage = "Generated. Review before deployment: APIM enforces immediately; ModSecurity depends on its engine mode.";
        }
        catch (ArgumentException ex) { TemplateOutput = ""; StatusMessage = "Invalid input: " + ex.Message; }
    }

    private void SaveTemplate()
    {
        var extension = Array.IndexOf(TemplateKinds, SelectedTemplateKind) switch { 2 => "xml", 3 => "conf", _ => "json" };
        SaveText(TemplateOutput, "agent-defense." + extension, $"{extension.ToUpperInvariant()}|*.{extension}|All files|*.*");
    }

    private void ExportIocs()
    {
        var csv = new StringBuilder("Indicator,Type,Context\r\n");
        foreach (var item in Iocs)
            csv.AppendJoin(',', new[] { item.Indicator, item.Type, item.Context }.Select(AgentTrafficAnalyzer.Csv)).Append("\r\n");
        SaveText(csv.ToString(), "historical-agent-iocs.csv", "CSV|*.csv");
    }

    private void GeneratePlaybook()
    {
        try
        {
            ContainmentOutput = AgentDefenseResponseGenerator.ContainmentPlaybook(new ContainmentPlaybookOptions
            {
                AppId = ContainmentAppId, UserPrincipalName = ContainmentUpn, BlockIps = Lines(ContainmentIps),
                EvidenceLookbackDays = ContainmentLookbackDays
            });
            StatusMessage = "Playbook generated in dry-run mode; review it before executing.";
        }
        catch (ArgumentException ex) { ContainmentOutput = ""; StatusMessage = "Invalid input: " + ex.Message; }
    }

    private async Task RunPostureAsync()
    {
        await RunAsync("Running read-only posture checks", async ct =>
        {
            PostureFindings.Clear();
            PostureSummary = "Checking; candidates require manual verification.";
            var credential = new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
            {
                TenantId = EntraConfigService.Instance.GetTenantId(),
                ClientId = EntraConfigService.Instance.GetGraphClientId(),
                AuthorityHost = AzureAuthorityHosts.AzurePublicCloud,
                RedirectUri = new Uri("http://localhost")
            });
            using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });
            string[] scopes =
            [
                "https://graph.microsoft.com/Policy.Read.All",
                "https://graph.microsoft.com/RoleManagement.Read.Directory",
                "https://graph.microsoft.com/Directory.Read.All",
                "https://graph.microsoft.com/Application.Read.All",
                "https://graph.microsoft.com/AuditLog.Read.All",
                "https://graph.microsoft.com/DeviceManagementConfiguration.Read.All"
            ];
            var service = new AgentDefensePostureService(new AgentDefenseGraphClient(http, credential, scopes));
            var findings = await service.RunAsync(new Progress<string>(message => StatusMessage = message), ct);
            foreach (var finding in findings.OrderBy(f => f.Status switch
                { PostureStatus.Fail => 0, PostureStatus.Warn => 1, PostureStatus.NotEvaluated => 2, _ => 3 }))
                PostureFindings.Add(finding);
            PostureSummary = $"{findings.Count(f => f.Status == PostureStatus.Fail)} fail, " +
                $"{findings.Count(f => f.Status == PostureStatus.Warn)} warn, " +
                $"{findings.Count(f => f.Status == PostureStatus.NotEvaluated)} not evaluated, " +
                $"{findings.Count(f => f.Status == PostureStatus.Manual)} manual review. Results do not prove coverage.";
            return PostureSummary;
        });
    }

    private void ExportPosture()
    {
        if (PostureFindings.Count == 0) { StatusMessage = "Run the posture check first."; return; }
        var csv = new StringBuilder("Area,Control,Status,Detail,Recommendation,Documentation\r\n");
        foreach (var finding in PostureFindings)
            csv.AppendJoin(',', new[] { finding.Area, finding.Control, finding.Status.ToString(), finding.Detail, finding.Recommendation, finding.DocUrl }
                .Select(AgentTrafficAnalyzer.Csv)).Append("\r\n");
        SaveText(csv.ToString(), "agent-defense-posture.csv", "CSV|*.csv");
    }

    private void OpenLink(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !AgentDefenseCatalog.IsTrustedLink(url))
        {
            StatusMessage = "Only trusted HTTPS guidance links can be opened.";
            return;
        }
        Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
    }

    private void CopyText(string text)
    {
        if (string.IsNullOrEmpty(text)) { StatusMessage = "Nothing to copy."; return; }
        Clipboard.SetText(text);
        StatusMessage = "Copied to clipboard.";
    }

    private void SaveText(string text, string name, string filter)
    {
        if (string.IsNullOrEmpty(text)) { StatusMessage = "Nothing to save."; return; }
        var dialog = new SaveFileDialog { FileName = name, Filter = filter, OverwritePrompt = true };
        if (dialog.ShowDialog() != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, text, new UTF8Encoding(true));
            StatusMessage = "Saved " + dialog.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            StatusMessage = "Save failed: " + ex.Message;
        }
    }

    private async Task RunAsync(string description, Func<CancellationToken, Task<string>> operation)
    {
        if (IsBusy) { StatusMessage = "Another operation is already running."; return; }
        IsBusy = true;
        _cancellation = new CancellationTokenSource();
        StatusMessage = description + "...";
        try { StatusMessage = await operation(_cancellation.Token); }
        catch (OperationCanceledException) { StatusMessage = description + " cancelled."; }
        catch (Exception ex)
        {
            StatusMessage = $"{description} failed: {ex.Message}";
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            IsBusy = false;
        }
    }
}
