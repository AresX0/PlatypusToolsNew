using System.Windows.Input;
using System.Windows.Forms;
using System;
using System.Diagnostics;
using PlatypusTools.Core.Utilities;
using PlatypusTools.Core.Services;

namespace PlatypusTools.UI.ViewModels
{
    public class MainWindowViewModel : BindableBase
    {
        /// <summary>
        /// Safely gets the MainWindow as an owner for child windows.
        /// Returns null if MainWindow is not available, not shown, or would cause a circular reference.
        /// </summary>
        private static System.Windows.Window? GetSafeOwner(System.Windows.Window? childWindow = null)
        {
            var mainWindow = System.Windows.Application.Current?.MainWindow;
            if (mainWindow == null) return null;
            if (!mainWindow.IsLoaded) return null;
            if (childWindow != null && ReferenceEquals(mainWindow, childWindow)) return null;
            return mainWindow;
        }

        #region Lazy ViewModel Initialization
        
        // Lazy<T> wrappers for all ViewModels - only created when first accessed
        private readonly Lazy<RecentCleanupViewModel> _recent = new(() => new RecentCleanupViewModel());
        private readonly Lazy<FileCleanerViewModel> _fileCleaner = new(() => new FileCleanerViewModel());
        private readonly Lazy<HiderViewModel> _hider = new(() => new HiderViewModel());
        private readonly Lazy<DuplicatesViewModel> _duplicates = new(() => new DuplicatesViewModel());
        private readonly Lazy<VideoCombinerViewModel> _videoCombiner = new(() => new VideoCombinerViewModel(ServiceContainer.GetService<VideoCombinerService>() ?? new VideoCombinerService()));
        private readonly Lazy<ImageConverterViewModel> _imageConverter = new(() => new ImageConverterViewModel());
        private readonly Lazy<ImageResizerViewModel> _imageResizer = new(() => new ImageResizerViewModel());
        private readonly Lazy<IconConverterViewModel> _iconConverter = new(() => new IconConverterViewModel());
        private readonly Lazy<UpscalerViewModel> _upscaler = new(() => new UpscalerViewModel());
        private readonly Lazy<BatchUpscaleViewModel> _batchUpscale = new(() => new BatchUpscaleViewModel());
        private readonly Lazy<DiskCleanupViewModel> _diskCleanup = new(() => new DiskCleanupViewModel());
        private readonly Lazy<PrivacyCleanerViewModel> _privacyCleaner = new(() => new PrivacyCleanerViewModel());
        private readonly Lazy<VideoConverterViewModel> _videoConverter = new(() => new VideoConverterViewModel());
        private readonly Lazy<EnhancedAudioPlayerViewModel> _enhancedAudioPlayer = new(() => new EnhancedAudioPlayerViewModel());
        private readonly Lazy<MetadataEditorViewModel> _metadataEditor = new(() => new MetadataEditorViewModel());
        private readonly Lazy<MultimediaEditorViewModel> _multimediaEditor = new(() => new MultimediaEditorViewModel());
        private readonly Lazy<SystemAuditViewModel> _systemAudit = new(() => new SystemAuditViewModel());
        private readonly Lazy<ForensicsAnalyzerViewModel> _forensicsAnalyzer = new(() => new ForensicsAnalyzerViewModel());
        private readonly Lazy<RebootAnalyzerViewModel> _rebootAnalyzer = new(() => new RebootAnalyzerViewModel());
        private readonly Lazy<SecureWipeViewModel> _secureWipe = new(() => new SecureWipeViewModel());
        private readonly Lazy<AdvancedForensicsViewModel> _advancedForensics = new(() => new AdvancedForensicsViewModel());
        private readonly Lazy<StartupManagerViewModel> _startupManager = new(() => new StartupManagerViewModel());
        private readonly Lazy<WebsiteDownloaderViewModel> _websiteDownloader = new(() => new WebsiteDownloaderViewModel());
        private readonly Lazy<FileAnalyzerViewModel> _fileAnalyzer = new(() => new FileAnalyzerViewModel());
        private readonly Lazy<MediaLibraryViewModel> _mediaLibrary = new(() => new MediaLibraryViewModel());
        private readonly Lazy<DiskSpaceAnalyzerViewModel> _diskSpaceAnalyzer = new(() => new DiskSpaceAnalyzerViewModel());
        private readonly Lazy<NetworkToolsViewModel> _networkTools = new(() => new NetworkToolsViewModel());
        private readonly Lazy<ProcessManagerViewModel> _processManager = new(() => new ProcessManagerViewModel());
        private readonly Lazy<RegistryCleanerViewModel> _registryCleaner = new(() => new RegistryCleanerViewModel());
        private readonly Lazy<ScheduledTasksViewModel> _scheduledTasks = new(() => new ScheduledTasksViewModel());
        private readonly Lazy<SystemRestoreViewModel> _systemRestore = new(() => new SystemRestoreViewModel());
        private readonly Lazy<ArchiveManagerViewModel> _archiveManager = new(() => new ArchiveManagerViewModel());
        private readonly Lazy<PdfToolsViewModel> _pdfTools = new(() => new PdfToolsViewModel());
        private readonly Lazy<BatchWatermarkViewModel> _batchWatermark = new(() => new BatchWatermarkViewModel());
        private readonly Lazy<ScreenshotViewModel> _screenshot = new(() => new ScreenshotViewModel());
        private readonly Lazy<BootableUSBViewModel> _bootableUSB = new(() => new BootableUSBViewModel());
        private readonly Lazy<EmptyFolderScannerViewModel> _emptyFolderScanner = new(() => new EmptyFolderScannerViewModel());
        private readonly Lazy<PluginManagerViewModel> _pluginManager = new(() => new PluginManagerViewModel());
        private readonly Lazy<RobocopyViewModel> _robocopy = new(() => new RobocopyViewModel());
        private readonly Lazy<FtpClientViewModel> _ftpClient = new(() => new FtpClientViewModel());
        private readonly Lazy<TerminalClientViewModel> _terminalClient = new(() => new TerminalClientViewModel());
        private readonly Lazy<SimpleBrowserViewModel> _simpleBrowser = new(() => new SimpleBrowserViewModel());
        private readonly Lazy<PlexBackupViewModel> _plexBackup = new(() => new PlexBackupViewModel());
        private readonly Lazy<IntunePackagerViewModel> _intunePackager = new(() => new IntunePackagerViewModel());
        private readonly Lazy<IntuneBackupSuiteViewModel> _intuneBackupSuite = new(() => new IntuneBackupSuiteViewModel());
        private readonly Lazy<HashScannerViewModel> _hashScanner = new(() => new HashScannerViewModel());
        private readonly Lazy<AdSecurityAnalyzerViewModel> _adSecurityAnalyzer = new(() => new AdSecurityAnalyzerViewModel());
        private readonly Lazy<CveSearchViewModel> _cveSearch = new(() => new CveSearchViewModel());
        private readonly Lazy<FileDiffViewModel> _fileDiff = new(() => new FileDiffViewModel());
        private readonly Lazy<BulkFileMoverViewModel> _bulkFileMover = new(() => new BulkFileMoverViewModel());
        private readonly Lazy<SymlinkManagerViewModel> _symlinkManager = new(() => new SymlinkManagerViewModel());
        private readonly Lazy<AudioTranscriptionViewModel> _audioTranscription = new(() => new AudioTranscriptionViewModel());
        private readonly Lazy<VideoMetadataViewModel> _videoMetadata = new(() => new VideoMetadataViewModel());
        private readonly Lazy<GifMakerViewModel> _gifMaker = new(() => new GifMakerViewModel());
        private readonly Lazy<ScheduledBackupViewModel> _scheduledBackup = new(() => new ScheduledBackupViewModel());
        private readonly Lazy<EnvironmentVariableManagerViewModel> _envVarManager = new(() => new EnvironmentVariableManagerViewModel());
        private readonly Lazy<WindowsServiceManagerViewModel> _windowsServiceManager = new(() => new WindowsServiceManagerViewModel());
        private readonly Lazy<ClipboardHistoryViewModel> _clipboardHistory = new(() => new ClipboardHistoryViewModel());
        private readonly Lazy<CloudSyncViewModel> _cloudSync = new(() => new CloudSyncViewModel());
        private readonly Lazy<DiskHealthViewModel> _diskHealth = new(() => new DiskHealthViewModel());
        private readonly Lazy<QrCodeViewModel> _qrCode = new(() => new QrCodeViewModel());
        private readonly Lazy<FileIntegrityViewModel> _fileIntegrity = new(() => new FileIntegrityViewModel());
        private readonly Lazy<CertificateManagerViewModel> _certificateManager = new(() => new CertificateManagerViewModel());
        private readonly Lazy<ColorPickerViewModel> _colorPicker = new(() => new ColorPickerViewModel());
        private readonly Lazy<BulkChecksumViewModel> _bulkChecksum = new(() => new BulkChecksumViewModel());
        private readonly Lazy<WifiPasswordViewModel> _wifiPassword = new(() => new WifiPasswordViewModel());
        private readonly Lazy<RemoteDashboardViewModel> _remoteDashboard = new(() => new RemoteDashboardViewModel());
        private readonly Lazy<SecurityVaultViewModel> _securityVault = new(() => new SecurityVaultViewModel());
        private readonly Lazy<SecureBrowserViewModel> _secureBrowser = new(() => new SecureBrowserViewModel());
        private readonly Lazy<AgentDefenseViewModel> _agentDefense = new(() => new AgentDefenseViewModel());
        private readonly Lazy<PolicyInspectorViewModel> _policyInspector = new(() => new PolicyInspectorViewModel());
        private readonly Lazy<MediaHubViewModel> _mediaHub = new(() => new MediaHubViewModel());
        private readonly Lazy<RemoteDesktopViewModel> _remoteDesktop = new(() => new RemoteDesktopViewModel());
        private readonly Lazy<MailClientViewModel> _mailClient = new(() => new MailClientViewModel());
        private readonly Lazy<SshKeyManagerViewModel> _sshKeyManager = new(() => new SshKeyManagerViewModel());
        private readonly Lazy<FileEncryptionViewModel> _fileEncryption = new(() => new FileEncryptionViewModel());
        private readonly Lazy<SystemHardeningViewModel> _systemHardening = new(() => new SystemHardeningViewModel());
        private readonly Lazy<NetworkTrafficViewModel> _networkTraffic = new(() => new NetworkTrafficViewModel());
        private readonly Lazy<TextEditorViewModel> _textEditor = new(() => new TextEditorViewModel());
        private readonly Lazy<WallpaperRotatorViewModel> _wallpaperRotator = new(() => new WallpaperRotatorViewModel());
        private readonly Lazy<ScreensaverViewModel> _screensaver = new(() => new ScreensaverViewModel());
        private readonly Lazy<PlatytalkViewModel> _platytalk = new(() => new PlatytalkViewModel());
        
        #endregion

        public MainWindowViewModel()
        {
            // Debug entry
            SimpleLogger.Debug("Initializing MainWindowViewModel with lazy loading");
            
            try
            {
                SimpleLogger.Debug("Creating commands");
                BrowseCommand = new RelayCommand(_ => Browse());
                SaveWorkspaceCommand = new RelayCommand(_ => SaveWorkspace());
                ExportConfigCommand = new RelayCommand(_ => ExportConfig());
                ImportConfigCommand = new RelayCommand(_ => ImportConfig());
                OpenRecentWorkspacesCommand = new RelayCommand(_ => OpenRecentWorkspaces());
                ExitCommand = new RelayCommand(_ => App.RequestExit());
                OpenHelpCommand = new RelayCommand(_ => OpenHelp());
                OpenArchivedScriptsCommand = new RelayCommand(_ => OpenArchivedScripts());
                RunArchivedScriptCommand = new RelayCommand(_ => RunArchivedScript());
                RunParityTestsCommand = new RelayCommand(_ => RunParityTests());
                OpenCredentialManagerCommand = new RelayCommand(_ => OpenCredentialManager());
                ToggleStagingInDuplicatesCommand = new RelayCommand(_ => DuplicatesStagingVisible = !DuplicatesStagingVisible);
                TogglePreviewPanelCommand = new RelayCommand(_ => DuplicatesPreviewVisible = !DuplicatesPreviewVisible);
                ToggleThemeCommand = new RelayCommand(_ => ToggleTheme());

                SimpleLogger.Debug("Commands created successfully");
                
                // Sync IsDarkTheme and CurrentThemeName properties with current theme (theme is loaded by App.xaml.cs before window creation)
                try
                {
                    var theme = PlatypusTools.UI.Services.ThemeManager.Instance.CurrentTheme;
                    CurrentThemeName = theme;
                    IsDarkTheme = string.Equals(theme, PlatypusTools.UI.Services.ThemeManager.Dark, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(theme, PlatypusTools.UI.Services.ThemeManager.LCARS, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(theme, PlatypusTools.UI.Services.ThemeManager.PipBoy, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(theme, PlatypusTools.UI.Services.ThemeManager.Klingon, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(theme, PlatypusTools.UI.Services.ThemeManager.KPopDemonHunters, StringComparison.OrdinalIgnoreCase);
                }
                catch { }
            
                SimpleLogger.Debug("MainWindowViewModel initialized successfully (ViewModels will be created on-demand)");
            }
            catch (Exception ex)
            {
                SimpleLogger.Error("MainWindowViewModel constructor" + " - " + ex.Message);
                throw;
            }
        }

        #region ViewModel Properties (Lazy-loaded)
        
        public RecentCleanupViewModel Recent => _recent.Value;
        public FileCleanerViewModel FileCleaner => _fileCleaner.Value;
        public HiderViewModel Hider => _hider.Value;
        public DuplicatesViewModel Duplicates => _duplicates.Value;
        public VideoCombinerViewModel VideoCombiner => _videoCombiner.Value;
        public ImageConverterViewModel ImageConverter => _imageConverter.Value;
        public ImageResizerViewModel ImageResizer => _imageResizer.Value;
        public IconConverterViewModel IconConverter => _iconConverter.Value;
        public UpscalerViewModel Upscaler => _upscaler.Value;
        public BatchUpscaleViewModel BatchUpscale => _batchUpscale.Value;
        public DiskCleanupViewModel DiskCleanup => _diskCleanup.Value;
        public PrivacyCleanerViewModel PrivacyCleaner => _privacyCleaner.Value;
        public VideoConverterViewModel VideoConverter => _videoConverter.Value;
        public EnhancedAudioPlayerViewModel EnhancedAudioPlayer => _enhancedAudioPlayer.Value;
        public MetadataEditorViewModel MetadataEditor => _metadataEditor.Value;
        public MultimediaEditorViewModel MultimediaEditor => _multimediaEditor.Value;
        public SystemAuditViewModel SystemAudit => _systemAudit.Value;
        public ForensicsAnalyzerViewModel ForensicsAnalyzer => _forensicsAnalyzer.Value;
        public RebootAnalyzerViewModel RebootAnalyzer => _rebootAnalyzer.Value;
        public SecureWipeViewModel SecureWipe => _secureWipe.Value;
        public AdvancedForensicsViewModel AdvancedForensics => _advancedForensics.Value;
        public StartupManagerViewModel StartupManager => _startupManager.Value;
        public WebsiteDownloaderViewModel WebsiteDownloader => _websiteDownloader.Value;
        public FileAnalyzerViewModel FileAnalyzer => _fileAnalyzer.Value;
        public MediaLibraryViewModel MediaLibrary => _mediaLibrary.Value;
        public DiskSpaceAnalyzerViewModel DiskSpaceAnalyzer => _diskSpaceAnalyzer.Value;
        public NetworkToolsViewModel NetworkTools => _networkTools.Value;
        public ProcessManagerViewModel ProcessManager => _processManager.Value;
        public RegistryCleanerViewModel RegistryCleaner => _registryCleaner.Value;
        public ScheduledTasksViewModel ScheduledTasks => _scheduledTasks.Value;
        public SystemRestoreViewModel SystemRestore => _systemRestore.Value;
        public ArchiveManagerViewModel ArchiveManager => _archiveManager.Value;
        public PdfToolsViewModel PdfTools => _pdfTools.Value;
        public BatchWatermarkViewModel BatchWatermark => _batchWatermark.Value;
        public ScreenshotViewModel Screenshot => _screenshot.Value;
        public BootableUSBViewModel BootableUSB => _bootableUSB.Value;
        public EmptyFolderScannerViewModel EmptyFolderScanner => _emptyFolderScanner.Value;
        public PluginManagerViewModel PluginManager => _pluginManager.Value;
        public RobocopyViewModel Robocopy => _robocopy.Value;
        public FtpClientViewModel FtpClient => _ftpClient.Value;
        public TerminalClientViewModel TerminalClient => _terminalClient.Value;
        public SimpleBrowserViewModel SimpleBrowser => _simpleBrowser.Value;
        public PlexBackupViewModel PlexBackup => _plexBackup.Value;
        public IntunePackagerViewModel IntunePackager => _intunePackager.Value;
        public IntuneBackupSuiteViewModel IntuneBackupSuite => _intuneBackupSuite.Value;
        public HashScannerViewModel HashScanner => _hashScanner.Value;
        public AdSecurityAnalyzerViewModel AdSecurityAnalyzer => _adSecurityAnalyzer.Value;
        public CveSearchViewModel CveSearch => _cveSearch.Value;
        public FileDiffViewModel FileDiff => _fileDiff.Value;
        public BulkFileMoverViewModel BulkFileMover => _bulkFileMover.Value;
        public SymlinkManagerViewModel SymlinkManager => _symlinkManager.Value;
        public AudioTranscriptionViewModel AudioTranscription => _audioTranscription.Value;
        public VideoMetadataViewModel VideoMetadata => _videoMetadata.Value;
        public GifMakerViewModel GifMaker => _gifMaker.Value;
        public ScheduledBackupViewModel ScheduledBackup => _scheduledBackup.Value;
        public EnvironmentVariableManagerViewModel EnvironmentVariableManager => _envVarManager.Value;
        public WindowsServiceManagerViewModel WindowsServiceManager => _windowsServiceManager.Value;
        public ClipboardHistoryViewModel ClipboardHistory => _clipboardHistory.Value;
        public CloudSyncViewModel CloudSync => _cloudSync.Value;
        public DiskHealthViewModel DiskHealth => _diskHealth.Value;
        public QrCodeViewModel QrCode => _qrCode.Value;
        public FileIntegrityViewModel FileIntegrity => _fileIntegrity.Value;
        public CertificateManagerViewModel CertificateManager => _certificateManager.Value;
        public ColorPickerViewModel ColorPicker => _colorPicker.Value;
        public BulkChecksumViewModel BulkChecksum => _bulkChecksum.Value;
        public WifiPasswordViewModel WifiPassword => _wifiPassword.Value;
        public RemoteDashboardViewModel RemoteDashboard => _remoteDashboard.Value;
        public SecurityVaultViewModel SecurityVault => _securityVault.Value;
        public SecureBrowserViewModel SecureBrowser => _secureBrowser.Value;
        internal Task ShutdownSecureBrowserAsync() =>
            _secureBrowser.IsValueCreated ? _secureBrowser.Value.ShutdownAsync() : Task.CompletedTask;
        public AgentDefenseViewModel AgentDefense => _agentDefense.Value;
        public PolicyInspectorViewModel PolicyInspector => _policyInspector.Value;
        public MediaHubViewModel MediaHub => _mediaHub.Value;
        public RemoteDesktopViewModel RemoteDesktop => _remoteDesktop.Value;
        public MailClientViewModel MailClient => _mailClient.Value;
        public SshKeyManagerViewModel SshKeyManager => _sshKeyManager.Value;
        public FileEncryptionViewModel FileEncryption => _fileEncryption.Value;
        public SystemHardeningViewModel SystemHardening => _systemHardening.Value;
        public NetworkTrafficViewModel NetworkTraffic => _networkTraffic.Value;
        public TextEditorViewModel TextEditor => _textEditor.Value;
        public WallpaperRotatorViewModel WallpaperRotator => _wallpaperRotator.Value;
        public ScreensaverViewModel Screensaver => _screensaver.Value;
        public PlatytalkViewModel Platytalk => _platytalk.Value;
        
        #endregion

        private string _selectedFolder = string.Empty;
        public string SelectedFolder { get => _selectedFolder; set { _selectedFolder = value; RaisePropertyChanged(); PropagateSelectedFolder(); } }

        public ICommand BrowseCommand { get; }
        public ICommand SaveWorkspaceCommand { get; }
        public ICommand ExportConfigCommand { get; }
        public ICommand ImportConfigCommand { get; }
        public ICommand OpenRecentWorkspacesCommand { get; }
        public ICommand ExitCommand { get; }
        public ICommand OpenHelpCommand { get; }
        public ICommand OpenArchivedScriptsCommand { get; }
        public ICommand RunArchivedScriptCommand { get; }
        public ICommand RunParityTestsCommand { get; }
        public ICommand OpenCredentialManagerCommand { get; }
        public ICommand ToggleStagingInDuplicatesCommand { get; }
        public ICommand TogglePreviewPanelCommand { get; }
        public ICommand ToggleThemeCommand { get; }
        
        // Proxy properties to avoid forcing DuplicatesViewModel creation at startup
        // These are only populated when Duplicates tab is accessed
        private bool _stagingVisible = true;
        public bool DuplicatesStagingVisible
        {
            get => _duplicates.IsValueCreated ? _duplicates.Value.StagingVisible : _stagingVisible;
            set
            {
                if (_duplicates.IsValueCreated)
                    _duplicates.Value.StagingVisible = value;
                else
                    _stagingVisible = value;
                RaisePropertyChanged();
            }
        }
        
        private bool _previewVisible = true;
        public bool DuplicatesPreviewVisible
        {
            get => _duplicates.IsValueCreated ? _duplicates.Value.PreviewVisible : _previewVisible;
            set
            {
                if (_duplicates.IsValueCreated)
                    _duplicates.Value.PreviewVisible = value;
                else
                    _previewVisible = value;
                RaisePropertyChanged();
            }
        }

        private bool _isDarkTheme;
        public bool IsDarkTheme { get => _isDarkTheme; set { _isDarkTheme = value; RaisePropertyChanged(); } }

        private string _currentThemeName = "Dark";
        public string CurrentThemeName { get => _currentThemeName; set { _currentThemeName = value; RaisePropertyChanged(); RaisePropertyChanged(nameof(CurrentThemeDisplayName)); RaisePropertyChanged(nameof(HeaderImage)); } }

        private static readonly System.Collections.Generic.Dictionary<string, string> _themeDisplayNames = new(System.StringComparer.OrdinalIgnoreCase)
        {
            { "LCARS", "SCI-FI" },
            { "Klingon", "Warrior" },
            { "PipBoy", "P-boy" },
            { "KPopDemonHunters", "KPOP" },
            { "HighContrast", "High Contrast" },
        };

        public string CurrentThemeDisplayName => _themeDisplayNames.TryGetValue(_currentThemeName, out var display) ? display : _currentThemeName;

        public string HeaderImage 
        {
            get
            {
                // Get the base directory for single-file publish compatibility
                var baseDir = AppContext.BaseDirectory;
                
                // First, check if current theme has a custom logo
                var customLogoPath = PlatypusTools.UI.Services.ThemeManager.GetThemeLogoPath(CurrentThemeName);
                if (!string.IsNullOrEmpty(customLogoPath) && System.IO.File.Exists(customLogoPath))
                {
                    return customLogoPath;
                }
                
                // Check for built-in theme-specific logos
                if (CurrentThemeName == PlatypusTools.UI.Services.ThemeManager.PipBoy)
                {
                    var pipBoyPath = System.IO.Path.Combine(baseDir, "Themes", "PipBoy.png");
                    if (System.IO.File.Exists(pipBoyPath))
                        return pipBoyPath;
                }
                else if (CurrentThemeName == PlatypusTools.UI.Services.ThemeManager.Klingon)
                {
                    var klingonPath = System.IO.Path.Combine(baseDir, "Assets", "Klingon.png");
                    if (System.IO.File.Exists(klingonPath))
                        return klingonPath;
                }
                
                // Try new PlatypusToolsLogo first, fall back to old platypus.png
                var newLogoPath = System.IO.Path.Combine(baseDir, "Assets", "PlatypusToolsLogo.png");
                if (System.IO.File.Exists(newLogoPath))
                    return newLogoPath;
                var platypusPath = System.IO.Path.Combine(baseDir, "Assets", "platypus.png");
                if (System.IO.File.Exists(platypusPath))
                    return platypusPath;
                return "Assets/PlatypusToolsLogo.png"; // Fallback
            }
        }

        private void Browse()
        {
            using var dlg = new FolderBrowserDialog();
            dlg.ShowNewFolderButton = true;
            if (!string.IsNullOrWhiteSpace(SelectedFolder)) dlg.SelectedPath = SelectedFolder;
            var res = dlg.ShowDialog();
            if (res == DialogResult.OK)
            {
                SelectedFolder = dlg.SelectedPath;
            }
        }

        private void PropagateSelectedFolder()
        {
            try
            {
                if (!string.IsNullOrWhiteSpace(SelectedFolder))
                {
                    FileCleaner.FolderPath = SelectedFolder;
                    Duplicates.FolderPath = SelectedFolder;
                    // For Recent cleaner, use as single target
                    Recent.TargetDirs = SelectedFolder;
                }
            }
            catch { }
        }

        private void OpenHelp()
        {
            try
            {
                var helpWindow = new PlatypusTools.UI.Views.HelpWindow();
                helpWindow.Owner = GetSafeOwner(helpWindow);
                helpWindow.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Error opening help: {ex.Message}", "Help Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void OpenArchivedScripts()
        {
            try
            {
                // Try to find ArchivedScripts folder starting from current directory and going up
                var cur = System.IO.Directory.GetCurrentDirectory();
                while (!string.IsNullOrEmpty(cur))
                {
                    var candidate = System.IO.Path.Combine(cur, "ArchivedScripts");
                    if (System.IO.Directory.Exists(candidate))
                    {
                        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer", $"\"{candidate}\"") { UseShellExecute = true });
                        return;
                    }
                    var parent = System.IO.Directory.GetParent(cur);
                    cur = parent?.FullName;
                }
                
                // Also try relative to app directory
                var appDir = AppDomain.CurrentDomain.BaseDirectory;
                var appCandidate = System.IO.Path.Combine(appDir, "ArchivedScripts");
                if (System.IO.Directory.Exists(appCandidate))
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer", $"\"{appCandidate}\"") { UseShellExecute = true });
                    return;
                }
                
                System.Windows.MessageBox.Show("ArchivedScripts folder not found. This feature is for development use.", "Not Found", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Error opening Archived Scripts: {ex.Message}", "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void RunArchivedScript()
        {
            try
            {
                var wnd = new PlatypusTools.UI.Views.ArchivedScriptRunnerWindow();
                wnd.Owner = GetSafeOwner(wnd);
                wnd.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Error opening Script Runner: {ex.Message}", "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void RunParityTests()
        {
            try
            {
                // Check if we're in a development environment with the test project
                var baseDir = AppContext.BaseDirectory;
                var testProjectPath = System.IO.Path.Combine(baseDir, "..", "..", "..", "..", "PlatypusTools.Core.Tests");
                var solutionPath = System.IO.Path.Combine(baseDir, "..", "..", "..", "..", "PlatypusTools.sln");
                
                if (!System.IO.Directory.Exists(testProjectPath) && !System.IO.File.Exists(solutionPath))
                {
                    System.Windows.MessageBox.Show(
                        "Parity Tests require the PlatypusTools source code and .NET SDK to be installed.\n\n" +
                        "This feature is intended for developers to verify that all services work correctly.\n\n" +
                        "To run tests:\n" +
                        "1. Clone the repository from GitHub\n" +
                        "2. Open a terminal in the solution folder\n" +
                        "3. Run: dotnet test",
                        "Parity Tests - Development Feature", 
                        System.Windows.MessageBoxButton.OK, 
                        System.Windows.MessageBoxImage.Information);
                    return;
                }
                
                System.Windows.MessageBox.Show("Running parity tests... This may take a moment.", "Parity Tests", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
                
                // Run dotnet test for the core test project and show output in a simple window
                var psi = new ProcessStartInfo("dotnet", "test --filter Category!=Integration") 
                { 
                    RedirectStandardOutput = true, 
                    RedirectStandardError = true, 
                    UseShellExecute = false, 
                    CreateNoWindow = true,
                    WorkingDirectory = System.IO.Path.GetDirectoryName(solutionPath) ?? baseDir
                };
                using var p = Process.Start(psi);
                if (p == null)
                {
                    var wndFail = new PlatypusTools.UI.Views.ScriptOutputWindow("Failed to start dotnet test process.");
                    wndFail.Owner = GetSafeOwner(wndFail);
                    wndFail.ShowDialog();
                    return;
                }
                var outStr = p.StandardOutput.ReadToEnd();
                var errStr = p.StandardError.ReadToEnd();
                p.WaitForExit();
                var wnd = new PlatypusTools.UI.Views.ScriptOutputWindow(outStr + "\n" + errStr);
                wnd.Owner = GetSafeOwner(wnd);
                wnd.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Error running Parity Tests: {ex.Message}", "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void OpenCredentialManager()
        {
            try
            {
                var wnd = new PlatypusTools.UI.Views.CredentialManagerWindow();
                wnd.Owner = GetSafeOwner(wnd);
                wnd.ShowDialog();
            }
            catch (Exception ex)
            {
                System.Windows.MessageBox.Show($"Error opening Credential Manager: {ex.Message}", "Error", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            }
        }

        private void SaveWorkspace()
        {
            try
            {
                var dlg = new Microsoft.Win32.SaveFileDialog();
                dlg.Filter = "Workspace files (*.ptws)|*.ptws|All files (*.*)|*.*";
                dlg.FileName = "workspace.ptws";
                var res = dlg.ShowDialog();
                if (res != true) return;

                var ws = new PlatypusTools.UI.Models.Workspace
                {
                    SelectedFolder = SelectedFolder,
                    FileCleanerTarget = FileCleaner.FolderPath,
                    FileCleanerFilter = FileCleaner.FileTypeFilter.ToString(),
                    RecentTargets = Recent.TargetDirs,
                    DuplicatesFolder = Duplicates.FolderPath
                };
                PlatypusTools.UI.Services.WorkspaceManager.SaveWorkspace(dlg.FileName, ws);
            }
            catch { }
        }

        private void ExportConfig()
        {
            try
            {
                var dlg = new Microsoft.Win32.SaveFileDialog();
                dlg.Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*";
                dlg.FileName = "platypus_config.json";
                if (dlg.ShowDialog() != true) return;

                var cfg = new
                {
                    SelectedFolder = SelectedFolder,
                    FileCleaner = new { Target = FileCleaner.FolderPath, Filter = FileCleaner.FileTypeFilter.ToString() },
                    Recent = new { Targets = Recent.TargetDirs },
                    Duplicates = new { Folder = Duplicates.FolderPath }
                };
                var txt = System.Text.Json.JsonSerializer.Serialize(cfg, new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
                System.IO.File.WriteAllText(dlg.FileName, txt);
            }
            catch { }
        }

        private void ImportConfig()
        {
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog();
                dlg.Filter = "JSON files (*.json)|*.json|All files (*.*)|*.*";
                if (dlg.ShowDialog() != true) return;
                var txt = System.IO.File.ReadAllText(dlg.FileName);
                var doc = System.Text.Json.JsonDocument.Parse(txt);
                if (doc.RootElement.TryGetProperty("SelectedFolder", out var sf)) SelectedFolder = sf.GetString() ?? SelectedFolder;
                if (doc.RootElement.TryGetProperty("FileCleaner", out var fc))
                {
                    if (fc.TryGetProperty("Target", out var targ)) FileCleaner.FolderPath = targ.GetString() ?? FileCleaner.FolderPath;
                }
                if (doc.RootElement.TryGetProperty("Recent", out var rc)) { if (rc.TryGetProperty("Targets", out var rt)) Recent.TargetDirs = rt.GetString() ?? Recent.TargetDirs; }
                if (doc.RootElement.TryGetProperty("Duplicates", out var dd)) { if (dd.TryGetProperty("Folder", out var df)) Duplicates.FolderPath = df.GetString() ?? Duplicates.FolderPath; }
            }
            catch { }
        }

        private void OpenRecentWorkspaces()
        {
            try
            {
                var wnd = new PlatypusTools.UI.Views.RecentWorkspacesWindow();
                wnd.Owner = GetSafeOwner(wnd);
                wnd.ShowDialog();
                if (wnd.SelectedPath != null && !wnd.IsFile)
                {
                    var ws = PlatypusTools.UI.Services.WorkspaceManager.LoadWorkspace<PlatypusTools.UI.Models.Workspace>(wnd.SelectedPath);
                    if (ws != null)
                    {
                        SelectedFolder = ws.SelectedFolder ?? SelectedFolder;
                        FileCleaner.FolderPath = ws.FileCleanerTarget ?? FileCleaner.FolderPath;
                        Recent.TargetDirs = ws.RecentTargets ?? Recent.TargetDirs;
                        Duplicates.FolderPath = ws.DuplicatesFolder ?? Duplicates.FolderPath;
                    }
                }
            }
            catch { }
        }

        private void ToggleTheme()
        {
            try
            {
                // Get all available themes: built-in + custom
                var builtInThemes = new[] { 
                    PlatypusTools.UI.Services.ThemeManager.Dark,
                    PlatypusTools.UI.Services.ThemeManager.Light,
                    PlatypusTools.UI.Services.ThemeManager.LCARS,
                    PlatypusTools.UI.Services.ThemeManager.Klingon,
                    PlatypusTools.UI.Services.ThemeManager.PipBoy,
                    PlatypusTools.UI.Services.ThemeManager.KPopDemonHunters,
                    PlatypusTools.UI.Services.ThemeManager.Glass,
                    PlatypusTools.UI.Services.ThemeManager.HighContrast
                };
                var customThemes = PlatypusTools.UI.Services.ThemeManager.GetCustomThemeNames();
                var allThemes = new System.Collections.Generic.List<string>(builtInThemes);
                allThemes.AddRange(customThemes);

                // Find current theme index and get next
                var currentIndex = allThemes.IndexOf(CurrentThemeName);
                var nextIndex = (currentIndex + 1) % allThemes.Count;
                var nextTheme = allThemes[nextIndex];

                CurrentThemeName = nextTheme;
                
                // Check if it's a custom theme
                var customPath = PlatypusTools.UI.Services.ThemeManager.GetCustomThemePath(nextTheme);
                if (customPath != null)
                {
                    PlatypusTools.UI.Services.ThemeManager.ApplyCustomTheme(nextTheme, customPath);
                    IsDarkTheme = PlatypusTools.UI.Services.ThemeManager.Instance.IsDarkTheme;
                }
                else
                {
                    PlatypusTools.UI.Services.ThemeManager.ApplyTheme(nextTheme);
                    IsDarkTheme = nextTheme != PlatypusTools.UI.Services.ThemeManager.Light 
                               && nextTheme != PlatypusTools.UI.Services.ThemeManager.Glass;
                }
                
                PlatypusTools.UI.Services.SettingsManager.Current.Theme = nextTheme;
                PlatypusTools.UI.Services.SettingsManager.SaveCurrent();
            }
            catch { }
        }
    }
}
