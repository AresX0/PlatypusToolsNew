using System;
using System.Collections.Generic;
using System.Windows;
using PlatypusTools.UI.ViewModels;

namespace PlatypusTools.UI.Services
{
    /// <summary>
    /// Service that provides tab visibility state and notifies the UI when visibility changes.
    /// Inherits BindableBase for WPF binding support.
    /// </summary>
    public class TabVisibilityService : BindableBase
    {
        private static TabVisibilityService? _instance;
        public static TabVisibilityService Instance => _instance ??= new TabVisibilityService();

        private Dictionary<string, Visibility> _tabVisibility = new();
        
        /// <summary>
        /// Event raised when any tab's visibility changes.
        /// </summary>
        public event EventHandler? VisibilityChanged;

        private TabVisibilityService()
        {
            // Subscribe to settings changes
            SettingsManager.Current.TabVisibilityChanged += OnSettingsTabVisibilityChanged;
            
            // Initialize from current settings
            RefreshFromSettings();
        }

        private void OnSettingsTabVisibilityChanged(object? sender, string tabKey)
        {
            RefreshFromSettings();
        }

        /// <summary>
        /// Refreshes all tab visibility states from current settings.
        /// Call this after settings are saved.
        /// </summary>
        public void RefreshFromSettings()
        {
            var settings = SettingsManager.Current;
            var tabDefinitions = SettingsManager.GetAllTabDefinitions();
            
            foreach (var tab in tabDefinitions)
            {
                var isVisible = settings.IsTabVisible(tab.Key);
                _tabVisibility[tab.Key] = isVisible ? Visibility.Visible : Visibility.Collapsed;
            }
            
            // Notify all properties changed
            OnPropertyChanged(string.Empty);
            VisibilityChanged?.Invoke(this, EventArgs.Empty);
        }

        /// <summary>
        /// Gets the visibility for a specific tab key.
        /// </summary>
        public Visibility GetVisibility(string tabKey)
        {
            if (string.IsNullOrEmpty(tabKey)) return Visibility.Visible;
            // Edition gating: tabs not allowed by the current edition are always Collapsed,
            // regardless of the user's saved settings.
            if (!PlatypusTools.Core.Services.EditionService.IsTabAllowed(tabKey))
                return Visibility.Collapsed;
            return _tabVisibility.TryGetValue(tabKey, out var visibility) ? visibility : Visibility.Visible;
        }

        // Individual tab visibility properties for direct binding
        // File Management
        public Visibility FileManagement => GetVisibility("FileManagement");
        public Visibility FileCleaner => GetVisibility("FileManagement.FileCleaner");
        public Visibility Duplicates => GetVisibility("FileManagement.Duplicates");
        public Visibility EmptyFolderScanner => GetVisibility("FileManagement.EmptyFolderScanner");
        public Visibility CloudSync => GetVisibility("FileManagement.CloudSync");

        // Multimedia
        public Visibility Multimedia => GetVisibility("Multimedia");
        public Visibility AudioPlayer => GetVisibility("Multimedia.Audio.AudioPlayer");
        public Visibility EnhancedAudioPlayer => GetVisibility("Multimedia.Audio.EnhancedAudioPlayer");
        public Visibility AudioTrim => GetVisibility("Multimedia.Audio.AudioTrim");
        public Visibility ImageEdit => GetVisibility("Multimedia.Image.ImageEdit");
        public Visibility ImageConverter => GetVisibility("Multimedia.Image.ImageConverter");
        public Visibility ImageResizer => GetVisibility("Multimedia.Image.ImageResizer");
        public Visibility IconConverter => GetVisibility("Multimedia.Image.IconConverter");
        public Visibility BatchWatermark => GetVisibility("Multimedia.Image.BatchWatermark");
        public Visibility ImageScaler => GetVisibility("Multimedia.Image.ImageScaler");
        public Visibility Model3DEditor => GetVisibility("Multimedia.Image.Model3DEditor");
        public Visibility VideoPlayer => GetVisibility("Multimedia.Video.VideoPlayer");
        public Visibility VideoEditor => GetVisibility("Multimedia.Video.VideoEditor");
        public Visibility Upscaler => GetVisibility("Multimedia.Video.Upscaler");
        public Visibility VideoCombiner => GetVisibility("Multimedia.Video.VideoCombiner");
        public Visibility VideoConverter => GetVisibility("Multimedia.Video.VideoConverter");
        public Visibility ExportQueue => GetVisibility("Multimedia.Video.ExportQueue");
        public Visibility MediaHub => GetVisibility("Multimedia.MediaHub");
        public Visibility MediaLibrary => GetVisibility("Multimedia.MediaLibrary");
        public Visibility ExternalTools => GetVisibility("Multimedia.ExternalTools");

        // System
        public Visibility System => GetVisibility("System");
        public Visibility DiskCleanup => GetVisibility("System.DiskCleanup");
        public Visibility PrivacyCleaner => GetVisibility("System.PrivacyCleaner");
        public Visibility RecentCleaner => GetVisibility("System.RecentCleaner");
        public Visibility StartupManager => GetVisibility("System.StartupManager");
        public Visibility ProcessManager => GetVisibility("System.ProcessManager");
        public Visibility RegistryCleaner => GetVisibility("System.RegistryCleaner");
        public Visibility ScheduledTasks => GetVisibility("System.ScheduledTasks");
        public Visibility SystemRestore => GetVisibility("System.SystemRestore");
        public Visibility WindowsUpdateRepair => GetVisibility("System.WindowsUpdateRepair");
        public Visibility Terminal => GetVisibility("System.Terminal");
        public Visibility JobQueue => GetVisibility("System.JobQueue");

        // Security
        public Visibility Security => GetVisibility("Security");
        public Visibility FolderHider => GetVisibility("Security.FolderHider");
        public Visibility SystemAudit => GetVisibility("Security.SystemAudit");
        public Visibility ForensicsAnalyzer => GetVisibility("Security.ForensicsAnalyzer");
        public Visibility RebootAnalyzer => GetVisibility("Security.RebootAnalyzer");
        public Visibility SecureWipe => GetVisibility("Security.SecureWipe");
        public Visibility AdvancedForensics => GetVisibility("Security.AdvancedForensics");
        public Visibility HashScanner => GetVisibility("Security.HashScanner");
        public Visibility AdSecurityAnalyzer => GetVisibility("Security.AdSecurityAnalyzer");
        public Visibility CveSearch => GetVisibility("Security.CveSearch");
        
        // Advanced Forensics sub-tabs
        public Visibility AdvancedForensicsMemory => GetVisibility("Security.AdvancedForensics.Memory");
        public Visibility AdvancedForensicsArtifacts => GetVisibility("Security.AdvancedForensics.Artifacts");
        public Visibility AdvancedForensicsTimeline => GetVisibility("Security.AdvancedForensics.Timeline");
        public Visibility AdvancedForensicsKusto => GetVisibility("Security.AdvancedForensics.Kusto");
        public Visibility AdvancedForensicsLocalKQL => GetVisibility("Security.AdvancedForensics.LocalKQL");
        public Visibility AdvancedForensicsMalware => GetVisibility("Security.AdvancedForensics.Malware");
        public Visibility AdvancedForensicsExtract => GetVisibility("Security.AdvancedForensics.Extract");
        public Visibility AdvancedForensicsOpenSearch => GetVisibility("Security.AdvancedForensics.OpenSearch");
        public Visibility AdvancedForensicsOSINT => GetVisibility("Security.AdvancedForensics.OSINT");
        public Visibility AdvancedForensicsSchedule => GetVisibility("Security.AdvancedForensics.Schedule");
        public Visibility AdvancedForensicsBrowser => GetVisibility("Security.AdvancedForensics.Browser");
        public Visibility AdvancedForensicsIOC => GetVisibility("Security.AdvancedForensics.IOC");
        public Visibility AdvancedForensicsRegistry => GetVisibility("Security.AdvancedForensics.Registry");
        public Visibility AdvancedForensicsPCAP => GetVisibility("Security.AdvancedForensics.PCAP");
        public Visibility AdvancedForensicsResults => GetVisibility("Security.AdvancedForensics.Results");

        // Metadata
        public Visibility Metadata => GetVisibility("Metadata");

        // Tools
        public Visibility Tools => GetVisibility("Tools");
        public Visibility WebsiteDownloader => GetVisibility("Tools.WebsiteDownloader");
        public Visibility FileAnalyzer => GetVisibility("Tools.FileAnalyzer");
        public Visibility DiskSpaceAnalyzer => GetVisibility("Tools.DiskSpaceAnalyzer");
        public Visibility NetworkTools => GetVisibility("Tools.NetworkTools");
        public Visibility ArchiveManager => GetVisibility("Tools.ArchiveManager");
        public Visibility PdfTools => GetVisibility("Tools.PdfTools");
        public Visibility Screenshot => GetVisibility("Tools.Screenshot");
        public Visibility BootableUSB => GetVisibility("Tools.BootableUSB");
        public Visibility PluginManager => GetVisibility("Tools.PluginManager");
        public Visibility FtpClient => GetVisibility("Tools.FtpClient");
        public Visibility TerminalClient => GetVisibility("Tools.TerminalClient");
        public Visibility SimpleBrowser => GetVisibility("Tools.SimpleBrowser");
        public Visibility PlexBackup => GetVisibility("Tools.PlexBackup");
        public Visibility ScreenRecorder => GetVisibility("Tools.ScreenRecorder");
        public Visibility IntunePackager => GetVisibility("Tools.IntunePackager");

        // FileManagement - Robocopy
        public Visibility Robocopy => GetVisibility("FileManagement.Robocopy");

        // FileManagement - New
        public Visibility FileDiff => GetVisibility("FileManagement.FileDiff");
        public Visibility BulkFileMover => GetVisibility("FileManagement.BulkFileMover");
        public Visibility SymlinkManager => GetVisibility("FileManagement.SymlinkManager");

        // Multimedia - Audio - New
        public Visibility AudioTranscription => GetVisibility("Multimedia.Audio.AudioTranscription");

        // Multimedia - Video - New
        public Visibility VideoMetadata => GetVisibility("Multimedia.Video.VideoMetadata");
        public Visibility GifMaker => GetVisibility("Multimedia.Video.GifMaker");

        // System - New
        public Visibility ScheduledBackup => GetVisibility("System.ScheduledBackup");
        public Visibility EnvironmentVariableManager => GetVisibility("System.EnvironmentVariableManager");
        public Visibility WindowsServiceManager => GetVisibility("System.WindowsServiceManager");
        public Visibility DiskHealth => GetVisibility("System.DiskHealth");
        public Visibility WifiPassword => GetVisibility("System.WifiPassword");
        public Visibility RemoteDashboard => GetVisibility("System.RemoteDashboard");
        public Visibility RemoteDesktop => GetVisibility("System.RemoteDesktop");
        public Visibility IntuneBackupSuite => GetVisibility("System.IntuneBackupSuite");
        public Visibility WallpaperRotator => GetVisibility("System.WallpaperRotator");
        public Visibility Screensaver => GetVisibility("System.Screensaver");

        // Security - New
        public Visibility FileIntegrity => GetVisibility("Security.FileIntegrity");
        public Visibility CertificateManager => GetVisibility("Security.CertificateManager");
        public Visibility SecurityVault => GetVisibility("Security.SecurityVault");
        public Visibility SecureBrowser => GetVisibility("Security.SecureBrowser");
        public Visibility AgentDefense => GetVisibility("Security.AgentDefense");
        public Visibility PolicyInspector => GetVisibility("Security.PolicyInspector");
        public Visibility Platytalk => GetVisibility("Security.Platytalk");

        // Tools - New
        public Visibility ClipboardHistory => GetVisibility("Tools.ClipboardHistory");
        public Visibility QrCode => GetVisibility("Tools.QrCode");
        public Visibility ColorPicker => GetVisibility("Tools.ColorPicker");
        public Visibility BulkChecksum => GetVisibility("Tools.BulkChecksum");
        public Visibility MailClient => GetVisibility("Tools.MailClient");

        // Tools - Text Editor
        public Visibility TextEditor => GetVisibility("Tools.TextEditor");

        // Tools - Notification Center (Phase 1.2)
        public Visibility NotificationCenter => GetVisibility("Tools.NotificationCenter");

        // Tools - Scripting Console (Phase 2.1)
        public Visibility ScriptingConsole => GetVisibility("Tools.ScriptingConsole");

        // Security - New Features
        public Visibility SshKeyManager => GetVisibility("Security.SshKeyManager");
        public Visibility FileEncryption => GetVisibility("Security.FileEncryption");
        public Visibility SystemHardening => GetVisibility("Security.SystemHardening");
        public Visibility NetworkTraffic => GetVisibility("Security.NetworkTraffic");

        // Security - Reorg launcher tabs (v4.0.3.10)
        public Visibility YaraScanner => GetVisibility("Security.YaraScanner");
        public Visibility EncryptedClipboard => GetVisibility("Security.EncryptedClipboard");
        public Visibility CredentialManager => GetVisibility("Security.CredentialManager");
    }
}
