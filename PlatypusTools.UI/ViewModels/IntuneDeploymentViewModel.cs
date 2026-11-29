using System.Collections.ObjectModel;
using System.Net.Http;
using System.Text;
using System.Windows;
using System.Windows.Input;
using Azure.Identity;
using Microsoft.Win32;
using PlatypusTools.Core.Services;
using PlatypusTools.Core.Services.Intune;
using PlatypusTools.UI.Services;

namespace PlatypusTools.UI.ViewModels;

public sealed class IntuneDeploymentViewModel : BindableBase, IDisposable
{
    private const string AppRead = "https://graph.microsoft.com/DeviceManagementApps.Read.All";
    private const string AppWrite = "https://graph.microsoft.com/DeviceManagementApps.ReadWrite.All";
    private const string GroupRead = "https://graph.microsoft.com/Group.Read.All";
    private readonly HttpClient _graphHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private readonly HttpClient _storageHttp = new(new HttpClientHandler { AllowAutoRedirect = false });
    private CancellationTokenSource? _operation;
    private IntuneWin32Preview? _uploadPreview;
    private IntuneStoreAssignmentPreview? _assignmentPreview;
    private string _tenantId = EntraConfigService.Instance.GetTenantId();
    private string _packagePath;
    private string _displayName = "", _description = "", _publisher = "", _installCommand = "", _uninstallCommand = "";
    private string _runAs = "system", _architectures = "x64", _minimumWindows = "Windows10_20H2";
    private string _detectionType = "File", _detectionPath = "", _detectionName = "", _productCode = "";
    private string _manifestPath = "", _groupMappings = "", _previewText = "";
    private string _status = "Preview first. No tenant changes occur until you explicitly confirm.";
    private bool _isBusy;

    public IntuneDeploymentViewModel(string? packagePath)
    {
        _packagePath = packagePath ?? "";
        BrowsePackageCommand = new RelayCommand(_ => BrowsePackage());
        BrowseManifestCommand = new RelayCommand(_ => BrowseManifest());
        PreviewUploadCommand = new AsyncRelayCommand(PreviewUploadAsync, () => !IsBusy);
        UploadCommand = new AsyncRelayCommand(UploadAsync, () => !IsBusy && _uploadPreview is not null);
        PreviewAssignmentsCommand = new AsyncRelayCommand(PreviewAssignmentsAsync, () => !IsBusy);
        ApplyAssignmentsCommand = new AsyncRelayCommand(ApplyAssignmentsAsync, () => !IsBusy && _assignmentPreview is not null);
        SelectReadyCommand = new RelayCommand(_ => SelectReady(), _ => !IsBusy);
        ClearSelectionCommand = new RelayCommand(_ => ClearSelection(), _ => !IsBusy);
        CancelCommand = new RelayCommand(_ => _operation?.Cancel(), _ => IsBusy);
    }

    public string TenantId { get => _tenantId; set { if (SetProperty(ref _tenantId, value)) { InvalidateUpload(); InvalidateAssignments(); } } }
    public string PackagePath { get => _packagePath; set { if (SetProperty(ref _packagePath, value)) InvalidateUpload(); } }
    public string DisplayName { get => _displayName; set { if (SetProperty(ref _displayName, value)) InvalidateUpload(); } }
    public string Description { get => _description; set { if (SetProperty(ref _description, value)) InvalidateUpload(); } }
    public string Publisher { get => _publisher; set { if (SetProperty(ref _publisher, value)) InvalidateUpload(); } }
    public string InstallCommand { get => _installCommand; set { if (SetProperty(ref _installCommand, value)) InvalidateUpload(); } }
    public string UninstallCommand { get => _uninstallCommand; set { if (SetProperty(ref _uninstallCommand, value)) InvalidateUpload(); } }
    public string RunAs { get => _runAs; set { if (SetProperty(ref _runAs, value)) InvalidateUpload(); } }
    public string Architectures { get => _architectures; set { if (SetProperty(ref _architectures, value)) InvalidateUpload(); } }
    public string MinimumWindows { get => _minimumWindows; set { if (SetProperty(ref _minimumWindows, value)) InvalidateUpload(); } }
    public string DetectionType { get => _detectionType; set { if (SetProperty(ref _detectionType, value)) InvalidateUpload(); } }
    public string DetectionPath { get => _detectionPath; set { if (SetProperty(ref _detectionPath, value)) InvalidateUpload(); } }
    public string DetectionName { get => _detectionName; set { if (SetProperty(ref _detectionName, value)) InvalidateUpload(); } }
    public string ProductCode { get => _productCode; set { if (SetProperty(ref _productCode, value)) InvalidateUpload(); } }
    public string ManifestPath { get => _manifestPath; set { if (SetProperty(ref _manifestPath, value)) InvalidateAssignments(); } }
    public string GroupMappings { get => _groupMappings; set { if (SetProperty(ref _groupMappings, value)) InvalidateAssignments(); } }
    public string PreviewText { get => _previewText; private set => SetProperty(ref _previewText, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value)) return;
            RaisePropertyChanged(nameof(IsNotBusy));
            UpdateCommands();
        }
    }
    public bool IsNotBusy => !IsBusy;
    public IReadOnlyList<string> Contexts { get; } = ["system", "user"];
    public IReadOnlyList<string> ArchitectureOptions { get; } = ["x64", "x86", "x86,x64", "arm64"];
    public IReadOnlyList<string> DetectionTypes { get; } = ["File", "MSI"];
    public ObservableCollection<IntuneAssignmentSelection> Assignments { get; } = [];

    public ICommand BrowsePackageCommand { get; }
    public ICommand BrowseManifestCommand { get; }
    public ICommand PreviewUploadCommand { get; }
    public ICommand UploadCommand { get; }
    public ICommand PreviewAssignmentsCommand { get; }
    public ICommand ApplyAssignmentsCommand { get; }
    public ICommand SelectReadyCommand { get; }
    public ICommand ClearSelectionCommand { get; }
    public ICommand CancelCommand { get; }

    private void BrowsePackage()
    {
        var dialog = new OpenFileDialog { Filter = "Intune packages|*.intunewin", Title = "Choose a packaged application" };
        if (dialog.ShowDialog() == true) PackagePath = dialog.FileName;
    }

    private void BrowseManifest()
    {
        var dialog = new OpenFileDialog { Filter = "JSON files|*.json", Title = "Choose a store-app assignment manifest" };
        if (dialog.ShowDialog() == true) ManifestPath = dialog.FileName;
    }

    private InteractiveBrowserCredential Credential(string tenantId)
    {
        if (!Guid.TryParse(tenantId, out _))
            throw new ArgumentException("Enter the specific tenant ID as a GUID before signing in.");
        return new InteractiveBrowserCredential(new InteractiveBrowserCredentialOptions
        {
            TenantId = tenantId,
            ClientId = EntraConfigService.Instance.GetGraphClientId(),
            AuthorityHost = AzureAuthorityHosts.AzurePublicCloud,
            RedirectUri = new Uri("http://localhost")
        });
    }

    private async Task PreviewUploadAsync()
    {
        await RunAsync(async ct =>
        {
            InvalidateUpload();
            var client = new IntuneGraphClient(_graphHttp, Credential(TenantId), [AppRead]);
            var service = new IntuneWin32UploadService(client, _storageHttp);
            var options = new IntuneWin32Options(TenantId, PackagePath, DisplayName, Description, Publisher,
                InstallCommand, UninstallCommand, RunAs, Architectures, MinimumWindows, DetectionType,
                DetectionPath, DetectionName, ProductCode);
            Status = "Inspecting the package and checking the tenant...";
            _uploadPreview = await service.PreviewAsync(options, ct);
            PreviewText = Describe(_uploadPreview);
            Status = "Preview ready. Upload creates a new, unassigned application only after confirmation.";
            UpdateCommands();
        });
    }

    private async Task UploadAsync()
    {
        var preview = _uploadPreview;
        if (preview is null) return;
        if (MessageBox.Show(Describe(preview) +
            "\n\nCreate this unassigned application in the specified tenant? Review the commands and detection rule carefully.",
            "Confirm Intune application creation", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await RunAsync(async ct =>
        {
            try
            {
                var client = new IntuneGraphClient(_graphHttp, Credential(preview.Options.TenantId), [AppWrite]);
                var service = new IntuneWin32UploadService(client, _storageHttp);
                var progress = new Progress<string>(message => Status = message);
                var id = await service.UploadAsync(preview, true, progress, ct);
                Status = $"Published unassigned application: {id}.";
            }
            finally { InvalidateUpload(clearPreview: false); }
        });
    }

    private async Task PreviewAssignmentsAsync()
    {
        await RunAsync(async ct =>
        {
            InvalidateAssignments();
            var client = new IntuneGraphClient(_graphHttp, Credential(TenantId), [AppRead, GroupRead]);
            var service = new IntuneStoreAssignmentService(client);
            Status = "Resolving applications, groups, and existing assignments...";
            _assignmentPreview = await service.PreviewAsync(TenantId, ManifestPath, GroupMappings, ct);
            foreach (var row in _assignmentPreview.Rows)
                Assignments.Add(new IntuneAssignmentSelection(row));
            Status = $"Previewed {Assignments.Count} rows. Select ready rows; uninstall assignments remove apps from targeted devices.";
            UpdateCommands();
        });
    }

    private async Task ApplyAssignmentsAsync()
    {
        var preview = _assignmentPreview;
        if (preview is null) return;
        var selected = Assignments.Where(item => item.IsSelected).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("Select at least one ready assignment.", "Intune assignments", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var message = new StringBuilder($"Tenant: {preview.TenantId}\nSelected assignments: {selected.Count}\n");
        var uninstalls = selected.Count(item => item.Row.Intent == "uninstall");
        if (uninstalls > 0) message.AppendLine($"WARNING: {uninstalls} assignment(s) will uninstall applications on targeted devices.");
        foreach (var item in selected.Take(20))
        {
            var row = item.Row;
            var description = (row.AppDescription ?? "(none)").Replace("\r", " ").Replace("\n", " ");
            if (description.Length > 160) description = description[..157] + "...";
            message.AppendLine($"{row.Intent}: {row.PackageName} [{row.AppId}, {row.AppType}, {item.LicenseContext}]");
            message.AppendLine($"  Description: {description}");
            message.AppendLine($"  Group: {row.GroupReference} -> {row.GroupName} [{row.GroupId}]");
        }
        if (selected.Count > 20) message.AppendLine($"... plus {selected.Count - 20} more selected rows shown in the preview.");
        message.AppendLine("\nApply these assignments? Existing assignments will not be replaced.");
        if (MessageBox.Show(message.ToString(), "Confirm Intune assignments", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;
        await RunAsync(async ct =>
        {
            try
            {
                var client = new IntuneGraphClient(_graphHttp, Credential(preview.TenantId), [AppWrite, GroupRead]);
                var service = new IntuneStoreAssignmentService(client);
                Status = "Rechecking the preview and applying selected assignments...";
                var applied = await service.ApplyAsync(preview, selected.Select(item => item.Row.Index).ToList(), true, ct);
                Status = $"Applied {applied.Count} assignment(s). Preview again before making further changes.";
            }
            finally { InvalidateAssignments(clearRows: false); }
        });
    }

    private async Task RunAsync(Func<CancellationToken, Task> action)
    {
        IsBusy = true;
        _operation = new CancellationTokenSource();
        try { await action(_operation.Token); }
        catch (OperationCanceledException) { Status = "Operation canceled; review the tenant before retrying."; }
        catch (Exception ex)
        {
            Status = "Intune operation failed: " + ex.Message;
            SimpleLogger.Error($"Intune operation failed: {ex.Message}");
            MessageBox.Show(ex.Message, "Intune deployment", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _operation.Dispose();
            _operation = null;
            IsBusy = false;
        }
    }

    private static string Describe(IntuneWin32Preview preview)
    {
        var options = preview.Options;
        var detection = options.DetectionType == "MSI"
            ? "MSI product code: " + options.ProductCode
            : $"File exists: {options.DetectionPath}\\{options.DetectionName}";
        return $"Tenant: {options.TenantId}\nApplication: {options.DisplayName}\nType: Win32\n" +
            $"Description: {options.Description}\nPublisher: {options.Publisher}\n" +
            $"Package: {options.PackagePath}\nSHA-256: {preview.PackageSha256}\nSetup: {preview.SetupFile}\n" +
            $"Encrypted content: {preview.EncryptedBytes:N0} bytes\nInstall: {options.InstallCommand}\n" +
            $"Uninstall: {options.UninstallCommand}\nRun as: {options.RunAsAccount}\nArchitectures: {options.Architectures}\n" +
            $"Minimum Windows release: {options.MinimumWindowsRelease}\nDetection: {detection}\nAssignments: none";
    }

    private void SelectReady()
    {
        foreach (var item in Assignments) item.IsSelected = item.Row.Status == "Ready";
    }

    private void ClearSelection()
    {
        foreach (var item in Assignments) item.IsSelected = false;
    }

    private void InvalidateUpload(bool clearPreview = true)
    {
        _uploadPreview = null;
        if (clearPreview) PreviewText = "";
        UpdateCommands();
    }

    private void InvalidateAssignments(bool clearRows = true)
    {
        _assignmentPreview = null;
        if (clearRows) Assignments.Clear();
        UpdateCommands();
    }

    private void UpdateCommands()
    {
        ((AsyncRelayCommand)PreviewUploadCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)UploadCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)PreviewAssignmentsCommand).RaiseCanExecuteChanged();
        ((AsyncRelayCommand)ApplyAssignmentsCommand).RaiseCanExecuteChanged();
        ((RelayCommand)SelectReadyCommand).RaiseCanExecuteChanged();
        ((RelayCommand)ClearSelectionCommand).RaiseCanExecuteChanged();
        ((RelayCommand)CancelCommand).RaiseCanExecuteChanged();
    }

    public void Cancel() => _operation?.Cancel();

    public void Dispose()
    {
        _graphHttp.Dispose();
        _storageHttp.Dispose();
    }
}

public sealed class IntuneAssignmentSelection(IntuneStoreAssignmentRow row) : BindableBase
{
    private bool _isSelected;
    public IntuneStoreAssignmentRow Row { get; } = row;
    public bool CanSelect => Row.Status == "Ready";
    public string LicenseContext => Row.AppType is null ? Row.LicenseType :
        Row.AppType.Equals("#microsoft.graph.microsoftStoreForBusinessApp", StringComparison.OrdinalIgnoreCase)
            ? $"{Row.LicenseType} (applied)"
            : $"{Row.LicenseType} (manifest only)";
    public bool IsSelected
    {
        get => _isSelected;
        set => SetProperty(ref _isSelected, CanSelect && value);
    }
}
