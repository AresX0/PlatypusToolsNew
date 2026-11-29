using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Microsoft.Win32;
using PlatypusTools.Core.Services;

namespace PlatypusTools.UI.ViewModels;

public sealed class PolicyInspectorViewModel : BindableBase
{
    private string _root = "";
    private string _mode = "Global Secure Access";
    private string _filter = "";
    private string? _selectedPath;
    private DecodedPolicy? _selectedPolicy;
    private string _preview = "";
    private string _status = "Choose a SecureKeyboard workspace or policy folder. Nothing is deployed.";
    private readonly List<string> _profiles = [];

    public PolicyInspectorViewModel()
    {
        BrowseCommand = new RelayCommand(_ => Browse());
        RefreshCommand = new RelayCommand(_ => Refresh());
        OpenFileCommand = new RelayCommand(_ => OpenSelected(false));
        OpenFolderCommand = new RelayCommand(_ => OpenSelected(true));
        ExportCommand = new RelayCommand(_ => Export());
    }

    public string Root { get => _root; set => SetProperty(ref _root, value); }
    public string Mode { get => _mode; set { if (SetProperty(ref _mode, value)) Refresh(); } }
    public IReadOnlyList<string> Modes { get; } = ["Global Secure Access", "AppLocker / WDAC"];
    public string Filter { get => _filter; set { if (SetProperty(ref _filter, value)) ApplyFilter(); } }
    public ObservableCollection<string> Profiles { get; } = [];
    public ObservableCollection<DecodedPolicy> DecodedPolicies { get; } = [];
    public string Preview { get => _preview; private set => SetProperty(ref _preview, value); }
    public string Status { get => _status; private set => SetProperty(ref _status, value); }
    public string? SelectedPath
    {
        get => _selectedPath;
        set { if (SetProperty(ref _selectedPath, value)) LoadSelected(); }
    }
    public DecodedPolicy? SelectedPolicy
    {
        get => _selectedPolicy;
        set { if (SetProperty(ref _selectedPolicy, value)) Preview = value?.Xml ?? ""; }
    }
    public ICommand BrowseCommand { get; }
    public ICommand RefreshCommand { get; }
    public ICommand OpenFileCommand { get; }
    public ICommand OpenFolderCommand { get; }
    public ICommand ExportCommand { get; }

    private void Browse()
    {
        var dialog = new OpenFolderDialog { Title = "Choose a workspace or policy folder" };
        if (dialog.ShowDialog() != true) return;
        Root = dialog.FolderName;
        Refresh();
    }

    private void Refresh()
    {
        _profiles.Clear();
        Profiles.Clear();
        SelectedPath = null;
        if (string.IsNullOrWhiteSpace(Root)) return;
        try
        {
            _profiles.AddRange(PolicyInspectionService.FindProfiles(Root, Mode == "AppLocker / WDAC"));
            ApplyFilter();
            Status = $"Found {_profiles.Count} profiles. Review before deploying.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            Status = "Policy search failed: " + ex.Message;
        }
    }

    private void ApplyFilter()
    {
        Profiles.Clear();
        foreach (var path in _profiles.Where(p => p.Contains(Filter, StringComparison.OrdinalIgnoreCase)))
            Profiles.Add(path);
    }

    private void LoadSelected()
    {
        DecodedPolicies.Clear();
        SelectedPolicy = null;
        Preview = "";
        if (string.IsNullOrEmpty(SelectedPath)) return;
        try
        {
            if (Mode == "Global Secure Access")
            {
                using var reader = new StreamReader(SelectedPath, detectEncodingFromByteOrderMarks: true);
                var buffer = new char[8001];
                var count = reader.ReadBlock(buffer, 0, buffer.Length);
                Preview = new string(buffer, 0, Math.Min(count, 8000)) + (count > 8000 ? "\n... (preview truncated)" : "");
                Status = "Preview loaded. Export copies the full selected file.";
                return;
            }

            foreach (var policy in PolicyInspectionService.DecodeApplicationPolicies(SelectedPath))
                DecodedPolicies.Add(policy);
            SelectedPolicy = DecodedPolicies.FirstOrDefault();
            Status = DecodedPolicies.Count == 0
                ? "No embedded AppLocker or WDAC XML was found."
                : $"Decoded {DecodedPolicies.Count} policies. Select one to view or export.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or System.Text.Json.JsonException)
        {
            Status = "Could not read the selected profile: " + ex.Message;
        }
    }

    private void OpenSelected(bool folder)
    {
        if (string.IsNullOrEmpty(SelectedPath)) { Status = "Select a profile first."; return; }
        var path = folder ? Path.GetDirectoryName(SelectedPath) : SelectedPath;
        if (path is null) { Status = "The selected profile has no parent folder."; return; }
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            Status = "Could not open the selected location: " + ex.Message;
        }
    }

    private void Export()
    {
        if (string.IsNullOrEmpty(SelectedPath)) { Status = "Select a profile first."; return; }
        if (Mode != "Global Secure Access" && SelectedPolicy is null) { Status = "Select a decoded policy first."; return; }
        var gsa = Mode == "Global Secure Access";
        var dialog = new SaveFileDialog
        {
            FileName = gsa ? Path.GetFileName(SelectedPath) : "application-policy.xml",
            Filter = gsa ? "JSON|*.json|All files|*.*" : "XML|*.xml"
        };
        if (dialog.ShowDialog() != true) return;
        try
        {
            if (gsa)
                File.Copy(SelectedPath, dialog.FileName, true);
            else
            {
                using var input = new StringReader(SelectedPolicy!.Xml);
                using var reader = System.Xml.XmlReader.Create(input, new System.Xml.XmlReaderSettings
                {
                    DtdProcessing = System.Xml.DtdProcessing.Prohibit,
                    XmlResolver = null
                });
                var document = System.Xml.Linq.XDocument.Load(reader, System.Xml.Linq.LoadOptions.PreserveWhitespace);
                using var writer = System.Xml.XmlWriter.Create(dialog.FileName, new System.Xml.XmlWriterSettings
                {
                    Encoding = new System.Text.UTF8Encoding(false)
                });
                document.Save(writer);
            }
            Status = "Exported " + dialog.FileName;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            Status = "Export failed: " + ex.Message;
        }
    }
}
