using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Input;
using PlatypusTools.Core.Services;

namespace PlatypusTools.UI.ViewModels
{
    public class MetadataTag : BindableBase
    {
        private string _key = string.Empty;
        public string Key
        {
            get => _key;
            set => SetProperty(ref _key, value);
        }

        private string _originalValue = string.Empty;
        public string OriginalValue
        {
            get => _originalValue;
            set => SetProperty(ref _originalValue, value);
        }

        private string _value = string.Empty;
        public string Value
        {
            get => _value;
            set 
            { 
                if (_value != value)
                {
                    _value = value; 
                    OnPropertyChanged();
                    // Auto-update IsModified based on comparison to OriginalValue
                    IsModified = _value != OriginalValue;
                }
            }
        }

        private bool _isModified;
        public bool IsModified
        {
            get => _isModified;
            set => SetProperty(ref _isModified, value);
        }
    }

    public class FolderFileMetadata : BindableBase
    {
        public string FullPath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public string Extension { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public string FileSizeFormatted => FileSize < 1024 ? $"{FileSize} B" 
            : FileSize < 1024 * 1024 ? $"{FileSize / 1024.0:F1} KB" 
            : FileSize < 1024 * 1024 * 1024 ? $"{FileSize / (1024.0 * 1024.0):F1} MB"
            : $"{FileSize / (1024.0 * 1024.0 * 1024.0):F2} GB";
        public string Title { get; set; } = string.Empty;
        public string Artist { get; set; } = string.Empty;
        public string Album { get; set; } = string.Empty;
        public DateTime DateCreated { get; set; }
        public DateTime DateModified { get; set; }
        public int TagCount { get; set; }
    }
    
    /// <summary>
    /// Represents an audio file in the batch tag editor with editable tag fields.
    /// </summary>
    public class BatchTagFile : BindableBase
    {
        public string FilePath { get; set; } = string.Empty;
        public string FileName => Path.GetFileName(FilePath);
        
        private bool _isSelected = true;
        public bool IsSelected { get => _isSelected; set => SetProperty(ref _isSelected, value); }
        
        private string _title = string.Empty;
        public string Title { get => _title; set => SetProperty(ref _title, value); }
        
        private string _artist = string.Empty;
        public string Artist { get => _artist; set => SetProperty(ref _artist, value); }
        
        private string _album = string.Empty;
        public string Album { get => _album; set => SetProperty(ref _album, value); }
        
        private string _genre = string.Empty;
        public string Genre { get => _genre; set => SetProperty(ref _genre, value); }
        
        private uint _year;
        public uint Year { get => _year; set => SetProperty(ref _year, value); }
        
        private uint _trackNumber;
        public uint TrackNumber { get => _trackNumber; set => SetProperty(ref _trackNumber, value); }
        
        private string _status = string.Empty;
        public string Status { get => _status; set => SetProperty(ref _status, value); }
    }

    public class MetadataEditorViewModel : BindableBase
    {
        private readonly IMetadataService _service;
        private string? _loadedFilePath;

        public ObservableCollection<MetadataTag> Metadata { get; } = new();

        private string _filePath = string.Empty;
        public string FilePath
        {
            get => _filePath;
            set 
            { 
                if (_filePath != value)
                {
                    _filePath = value; 
                    _loadedFilePath = null;
                    OnPropertyChanged(); 
                    (LoadMetadataCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        private string _statusMessage = "Ready";
        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        private bool _isLoading;
        public bool IsLoading
        {
            get => _isLoading;
            set
            {
                _isLoading = value;
                OnPropertyChanged();
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
        }

        // File type detection
        private string _fileTypeDisplay = string.Empty;
        public string FileTypeDisplay
        {
            get => _fileTypeDisplay;
            set { _fileTypeDisplay = value; OnPropertyChanged(); }
        }

        public bool IsVideoFile => !string.IsNullOrEmpty(FilePath) && 
            new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm", ".mpeg", ".mpg", ".m4v" }
            .Contains(Path.GetExtension(FilePath).ToLowerInvariant());

        public bool IsPictureFile => !string.IsNullOrEmpty(FilePath) && 
            new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tiff", ".webp", ".raw", ".cr2", ".nef" }
            .Contains(Path.GetExtension(FilePath).ToLowerInvariant());

        public bool IsAudioFile => !string.IsNullOrEmpty(FilePath) && 
            new[] { ".mp3", ".flac", ".wav", ".aac", ".ogg", ".wma", ".m4a", ".opus" }
            .Contains(Path.GetExtension(FilePath).ToLowerInvariant());

        public bool IsTextFile => !string.IsNullOrEmpty(FilePath) && 
            new[] { ".txt", ".pdf", ".doc", ".docx", ".rtf", ".md", ".xml", ".json" }
            .Contains(Path.GetExtension(FilePath).ToLowerInvariant());

        // Universal tags (always shown)
        private string _owner = string.Empty;
        public string Owner
        {
            get => _owner;
            set { _owner = value; OnPropertyChanged(); UpdateTag("XMP:OwnerName", value); }
        }

        // Common tags for quick access
        private string _title = string.Empty;
        public string Title
        {
            get => _title;
            set { _title = value; OnPropertyChanged(); UpdateTag("Title", value); }
        }

        private string _artist = string.Empty;
        public string Artist
        {
            get => _artist;
            set { _artist = value; OnPropertyChanged(); UpdateTag("Artist", value); }
        }

        private string _album = string.Empty;
        public string Album
        {
            get => _album;
            set { _album = value; OnPropertyChanged(); UpdateTag("Album", value); }
        }

        private string _comment = string.Empty;
        public string Comment
        {
            get => _comment;
            set { _comment = value; OnPropertyChanged(); UpdateTag("Comment", value); }
        }

        private string _copyright = string.Empty;
        public string Copyright
        {
            get => _copyright;
            set { _copyright = value; OnPropertyChanged(); UpdateTag("Copyright", value); }
        }

        // Video-specific tags
        private string _series = string.Empty;
        public string Series
        {
            get => _series;
            set { _series = value; OnPropertyChanged(); UpdateTag("XMP:Series", value); }
        }

        private string _episode = string.Empty;
        public string Episode
        {
            get => _episode;
            set { _episode = value; OnPropertyChanged(); UpdateTag("XMP:Episode", value); }
        }

        private string _movieName = string.Empty;
        public string MovieName
        {
            get => _movieName;
            set { _movieName = value; OnPropertyChanged(); UpdateTag("XMP:MovieName", value); }
        }

        // Text-specific tags
        private string _version = string.Empty;
        public string Version
        {
            get => _version;
            set { _version = value; OnPropertyChanged(); UpdateTag("XMP:Version", value); }
        }

        private string _author = string.Empty;
        public string Author
        {
            get => _author;
            set { _author = value; OnPropertyChanged(); UpdateTag("Author", value); }
        }

        private bool _isExifToolMissing;
        public bool IsExifToolMissing
        {
            get => _isExifToolMissing;
            set { _isExifToolMissing = value; OnPropertyChanged(); }
        }

        // Folder analysis properties
        public ObservableCollection<FolderFileMetadata> FolderFiles { get; } = new();

        private string _folderPath = string.Empty;
        public string FolderPath
        {
            get => _folderPath;
            set 
            { 
                if (_folderPath != value)
                {
                    _folderPath = value; 
                    OnPropertyChanged(); 
                    (ScanFolderCommand as RelayCommand)?.RaiseCanExecuteChanged();
                    System.Windows.Input.CommandManager.InvalidateRequerySuggested();
                }
            }
        }

        private string _folderStatusMessage = "Select a folder to scan";
        public string FolderStatusMessage
        {
            get => _folderStatusMessage;
            set { _folderStatusMessage = value; OnPropertyChanged(); }
        }

        private bool _isFolderScanning;
        public bool IsFolderScanning
        {
            get => _isFolderScanning;
            set { _isFolderScanning = value; OnPropertyChanged(); }
        }

        private bool _includeSubfolders = true;
        public bool IncludeSubfolders
        {
            get => _includeSubfolders;
            set { _includeSubfolders = value; OnPropertyChanged(); }
        }

        private int _selectedFileFilterIndex;
        public int SelectedFileFilterIndex
        {
            get => _selectedFileFilterIndex;
            set { _selectedFileFilterIndex = value; OnPropertyChanged(); }
        }

        private FolderFileMetadata? _selectedFolderFile;
        public FolderFileMetadata? SelectedFolderFile
        {
            get => _selectedFolderFile;
            set { _selectedFolderFile = value; OnPropertyChanged(); }
        }

        public bool HasModifiedTags => Metadata.Any(m => m.IsModified);

        public ICommand BrowseFileCommand { get; }
        public ICommand LoadMetadataCommand { get; }
        public ICommand SaveMetadataCommand { get; }
        public ICommand ExportMetadataCommand { get; }
        public ICommand ClearAllCommand { get; }
        public ICommand AddTagCommand { get; }
        public ICommand RemoveTagCommand { get; }
        public ICommand OpenExifToolWebsiteCommand { get; }

        // Folder commands
        public ICommand BrowseFolderCommand { get; }
        public ICommand ScanFolderCommand { get; }
        public ICommand ExportToCsvCommand { get; }
        public ICommand OpenSelectedFileCommand { get; }
        
        // Batch Tag Editor commands
        public ICommand BatchAddFilesCommand { get; }
        public ICommand BatchAddFolderCommand { get; }
        public ICommand BatchClearFilesCommand { get; }
        public ICommand BatchSaveAllCommand { get; }
        public ICommand BatchSetCommonFieldCommand { get; }
        public ICommand BatchAutoNumberCommand { get; }
        
        public ObservableCollection<BatchTagFile> BatchFiles { get; } = new();
        
        private string _batchCommonArtist = string.Empty;
        public string BatchCommonArtist { get => _batchCommonArtist; set => SetProperty(ref _batchCommonArtist, value); }
        
        private string _batchCommonAlbum = string.Empty;
        public string BatchCommonAlbum { get => _batchCommonAlbum; set => SetProperty(ref _batchCommonAlbum, value); }
        
        private string _batchCommonGenre = string.Empty;
        public string BatchCommonGenre { get => _batchCommonGenre; set => SetProperty(ref _batchCommonGenre, value); }
        
        private uint _batchCommonYear;
        public uint BatchCommonYear { get => _batchCommonYear; set => SetProperty(ref _batchCommonYear, value); }
        
        private string _batchStatusMessage = "Add audio files to edit tags in bulk";
        public string BatchStatusMessage { get => _batchStatusMessage; set => SetProperty(ref _batchStatusMessage, value); }
        
        private bool _isBatchProcessing;
        public bool IsBatchProcessing { get => _isBatchProcessing; set => SetProperty(ref _isBatchProcessing, value); }
        
        private int _batchProgress;
        public int BatchProgress { get => _batchProgress; set => SetProperty(ref _batchProgress, value); }
        
        /// <summary>
        /// ViewModel for metadata templates management.
        /// </summary>
        public MetadataTemplateViewModel TemplateViewModel { get; }

        public MetadataEditorViewModel() : this(new MetadataServiceEnhanced()) { }

        public MetadataEditorViewModel(IMetadataService service)
        {
            _service = service;
            
            // Initialize the template ViewModel
            TemplateViewModel = new MetadataTemplateViewModel();
            
            // Initialize templates directory
            var templatesDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PlatypusTools", "MetadataTemplates");
            _ = TemplateViewModel.InitializeAsync(templatesDir);

            BrowseFileCommand = new RelayCommand(_ => BrowseFile());
            LoadMetadataCommand = new RelayCommand(_ => LoadMetadata(), _ => !string.IsNullOrEmpty(FilePath));
            SaveMetadataCommand = new RelayCommand(_ => SaveMetadata(), _ => Metadata.Any(m => m.IsModified));
            ExportMetadataCommand = new RelayCommand(_ => ExportMetadata(),
                _ => !IsLoading && _loadedFilePath == FilePath && Metadata.Any());
            Metadata.CollectionChanged += (_, _) => System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            ClearAllCommand = new RelayCommand(_ => ClearAll(), _ => Metadata.Any());
            AddTagCommand = new RelayCommand(_ => AddTag());
            RemoveTagCommand = new RelayCommand(obj => RemoveTag(obj as MetadataTag));
            OpenExifToolWebsiteCommand = new RelayCommand(_ => OpenExifToolWebsite());

            // Folder commands
            BrowseFolderCommand = new RelayCommand(_ => BrowseFolder());
            ScanFolderCommand = new RelayCommand(_ => ScanFolder(), _ => !string.IsNullOrEmpty(FolderPath));
            ExportToCsvCommand = new RelayCommand(_ => ExportToCsv(), _ => FolderFiles.Any());
            OpenSelectedFileCommand = new RelayCommand(_ => OpenSelectedFile(), _ => SelectedFolderFile != null);
            
            // Batch Tag Editor commands
            BatchAddFilesCommand = new RelayCommand(_ => BatchAddFiles());
            BatchAddFolderCommand = new RelayCommand(_ => BatchAddFolder());
            BatchClearFilesCommand = new RelayCommand(_ => { BatchFiles.Clear(); BatchStatusMessage = "Cleared all files"; });
            BatchSaveAllCommand = new RelayCommand(async _ => await BatchSaveAllAsync(), _ => BatchFiles.Any() && !IsBatchProcessing);
            BatchSetCommonFieldCommand = new RelayCommand(param => BatchSetCommonField(param as string));
            BatchAutoNumberCommand = new RelayCommand(_ => BatchAutoNumber(), _ => BatchFiles.Any());

            IsExifToolMissing = !_service.IsExifToolAvailable();
            if (IsExifToolMissing)
            {
                StatusMessage = "⚠️ ExifTool not found. Please install ExifTool to use this feature.";
            }
        }

        private void BrowseFile()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "All Files (*.*)|*.*|Images (*.jpg;*.png;*.gif)|*.jpg;*.png;*.gif|Videos (*.mp4;*.mkv;*.avi)|*.mp4;*.mkv;*.avi|Audio (*.mp3;*.flac;*.wav)|*.mp3;*.flac;*.wav",
                Title = "Select file to edit metadata"
            };

            if (dialog.ShowDialog() == true)
            {
                FilePath = dialog.FileName;
                LoadMetadata();
            }
        }

        private async void LoadMetadata()
        {
            _loadedFilePath = null;
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            if (string.IsNullOrEmpty(FilePath))
            {
                StatusMessage = "Please select a file first";
                return;
            }

            if (!File.Exists(FilePath))
            {
                StatusMessage = $"File not found: {FilePath}";
                return;
            }

            if (!_service.IsExifToolAvailable())
            {
                var exifPath = _service.GetExifToolPath();
                StatusMessage = $"ExifTool not found. Expected at: {exifPath}";
                IsExifToolMissing = true;
                return;
            }

            IsLoading = true;
            StatusMessage = "Loading metadata...";
            
            // Unsubscribe from existing tags before clearing
            foreach (var tag in Metadata)
            {
                tag.PropertyChanged -= Tag_PropertyChanged;
            }
            Metadata.Clear();

            try
            {
                var loadedFilePath = FilePath;
                var metadata = await _service.ReadMetadata(loadedFilePath);

                foreach (var kvp in metadata.OrderBy(k => k.Key))
                {
                    var tag = new MetadataTag { Key = kvp.Key, Value = kvp.Value, OriginalValue = kvp.Value };
                    tag.PropertyChanged += Tag_PropertyChanged;
                    Metadata.Add(tag);
                }

                // Update file type display
                UpdateFileTypeDisplay();

                // Populate common tags - try various tag names
                Title = GetTagValue(metadata, "Title", "XMP:Title");
                Artist = GetTagValue(metadata, "Artist", "XMP:Artist", "Creator");
                Album = GetTagValue(metadata, "Album", "XMP:Album");
                Comment = GetTagValue(metadata, "Comment", "XMP:Description", "Description");
                Copyright = GetTagValue(metadata, "Copyright", "XMP:Rights", "Rights");
                Owner = GetTagValue(metadata, "OwnerName", "XMP:OwnerName");
                
                // Video-specific tags
                Series = GetTagValue(metadata, "Series", "XMP:Series");
                Episode = GetTagValue(metadata, "Episode", "XMP:Episode");
                MovieName = GetTagValue(metadata, "MovieName", "XMP:MovieName");
                
                // Text-specific tags
                Version = GetTagValue(metadata, "Version", "XMP:Version");
                Author = GetTagValue(metadata, "Author", "XMP:Author", "Creator");

                _loadedFilePath = loadedFilePath;
                StatusMessage = $"Loaded {Metadata.Count} metadata tags";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void ExportMetadata()
        {
            var sourceFile = _loadedFilePath;
            if (string.IsNullOrEmpty(sourceFile) || sourceFile != FilePath || IsLoading)
            {
                StatusMessage = "Load metadata before exporting.";
                return;
            }

            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "JSON files (*.json)|*.json",
                FileName = $"{Path.GetFileName(sourceFile)}.metadata.json",
                Title = "Export Metadata to JSON"
            };

            if (dialog.ShowDialog() != true)
                return;

            try
            {
                WriteMetadataExport(dialog.FileName, sourceFile, Metadata);
                StatusMessage = $"Exported {Metadata.Count} metadata tags to JSON";
            }
            catch (Exception ex)
            {
                StatusMessage = $"Export failed: {ex.Message}";
            }
        }

        internal static void WriteMetadataExport(string destination, string sourceFile, IEnumerable<MetadataTag> tags)
        {
            if (string.Equals(Path.GetFullPath(destination), Path.GetFullPath(sourceFile), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The export file cannot be the source file.");

            var export = new
            {
                SourceFile = sourceFile,
                Metadata = tags.Select(tag => new { tag.Key, tag.Value }).ToArray()
            };
            var json = JsonSerializer.Serialize(export, new JsonSerializerOptions
            {
                WriteIndented = true,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            File.WriteAllText(destination, json);
        }

        private string GetTagValue(Dictionary<string, string> metadata, params string[] tagNames)
        {
            foreach (var tagName in tagNames)
            {
                if (metadata.TryGetValue(tagName, out var value) && !string.IsNullOrEmpty(value))
                    return value;
            }
            return string.Empty;
        }

        private void UpdateFileTypeDisplay()
        {
            var ext = Path.GetExtension(FilePath).ToLowerInvariant();
            FileTypeDisplay = ext switch
            {
                ".mp4" or ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".webm" => "- Video File",
                ".jpg" or ".jpeg" or ".png" or ".gif" or ".bmp" or ".tiff" or ".webp" => "- Picture File",
                ".mp3" or ".flac" or ".wav" or ".aac" or ".ogg" or ".wma" or ".m4a" => "- Audio File",
                ".txt" or ".pdf" or ".doc" or ".docx" or ".rtf" or ".md" => "- Text File",
                _ => $"- {ext.TrimStart('.')}"
            };
            
            // Notify file type changes
            OnPropertyChanged(nameof(IsVideoFile));
            OnPropertyChanged(nameof(IsPictureFile));
            OnPropertyChanged(nameof(IsAudioFile));
            OnPropertyChanged(nameof(IsTextFile));
        }

        private async void SaveMetadata()
        {
            if (!File.Exists(FilePath))
            {
                StatusMessage = "File not found";
                return;
            }

            IsLoading = true;
            StatusMessage = "Saving metadata...";

            try
            {
                var modifiedTags = Metadata.Where(m => m.IsModified)
                    .ToDictionary(m => m.Key, m => m.Value);

                System.Diagnostics.Debug.WriteLine($"[MetadataEditorViewModel] SaveMetadata called");
                System.Diagnostics.Debug.WriteLine($"[MetadataEditorViewModel] File: {FilePath}");
                System.Diagnostics.Debug.WriteLine($"[MetadataEditorViewModel] Modified tags count: {modifiedTags.Count}");
                foreach (var tag in modifiedTags)
                {
                    System.Diagnostics.Debug.WriteLine($"[MetadataEditorViewModel]   {tag.Key} = {tag.Value}");
                }

                if (modifiedTags.Any())
                {
                    var success = await _service.WriteMetadata(FilePath, modifiedTags);
                    System.Diagnostics.Debug.WriteLine($"[MetadataEditorViewModel] WriteMetadata result: {success}");
                    
                    if (success)
                    {
                        foreach (var tag in Metadata)
                        {
                            tag.OriginalValue = tag.Value;
                            tag.IsModified = false;
                        }
                        
                        StatusMessage = $"Saved {modifiedTags.Count} metadata tags";
                    }
                    else
                    {
                        StatusMessage = "Failed to save metadata - check debug output for details";
                    }
                }
                else
                {
                    StatusMessage = "No changes to save";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        private async void ClearAll()
        {
            if (!File.Exists(FilePath))
            {
                StatusMessage = "File not found";
                return;
            }

            IsLoading = true;
            StatusMessage = "Clearing all metadata...";

            try
            {
                var allTags = Metadata.Select(m => m.Key).ToArray();
                var success = await _service.ClearMetadata(FilePath, allTags);
                
                if (success)
                {
                    Metadata.Clear();
                    Title = Artist = Album = Comment = Copyright = string.Empty;
                    StatusMessage = "All metadata cleared";
                }
                else
                {
                    StatusMessage = "Failed to clear metadata";
                }
            }
            catch (Exception ex)
            {
                StatusMessage = $"Error: {ex.Message}";
            }
            finally
            {
                IsLoading = false;
            }
        }

        private void AddTag()
        {
            var newTag = new MetadataTag { Key = "NewTag", Value = string.Empty, IsModified = true };
            Metadata.Add(newTag);
        }

        private void RemoveTag(MetadataTag? tag)
        {
            if (tag != null)
                Metadata.Remove(tag);
        }

        private void OpenExifToolWebsite()
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "https://exiftool.org/",
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                StatusMessage = $"Failed to open browser: {ex.Message}";
            }
        }

        private void UpdateTag(string key, string value)
        {
            var existing = Metadata.FirstOrDefault(m => m.Key == key);
            if (existing != null)
            {
                existing.Value = value;
                existing.IsModified = true;
            }
            else if (!string.IsNullOrEmpty(value))
            {
                var tag = new MetadataTag { Key = key, Value = value, OriginalValue = "", IsModified = true };
                tag.PropertyChanged += Tag_PropertyChanged;
                Metadata.Add(tag);
            }
            RefreshSaveCommand();
        }

        private void Tag_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(MetadataTag.IsModified))
            {
                RefreshSaveCommand();
            }
        }

        private void RefreshSaveCommand()
        {
            OnPropertyChanged(nameof(HasModifiedTags));
            (SaveMetadataCommand as RelayCommand)?.RaiseCanExecuteChanged();
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }

        // Folder analysis methods
        private void BrowseFolder()
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select folder to scan for metadata",
                UseDescriptionForTitle = true
            };

            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                FolderPath = dialog.SelectedPath;
            }
        }

        private async void ScanFolder()
        {
            if (!Directory.Exists(FolderPath))
            {
                FolderStatusMessage = "Folder not found";
                return;
            }

            IsFolderScanning = true;
            FolderStatusMessage = "Scanning folder...";
            FolderFiles.Clear();

            try
            {
                var searchOption = IncludeSubfolders ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                var extensions = GetFilterExtensions();
                
                var files = Directory.GetFiles(FolderPath, "*.*", searchOption)
                    .Where(f => extensions.Length == 0 || extensions.Any(ext => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                FolderStatusMessage = $"Found {files.Count} files, reading metadata...";

                int processed = 0;
                foreach (var file in files)
                {
                    try
                    {
                        var fileInfo = new FileInfo(file);
                        var fileMetadata = new FolderFileMetadata
                        {
                            FullPath = file,
                            FileName = fileInfo.Name,
                            Extension = fileInfo.Extension,
                            FileSize = fileInfo.Length,
                            DateCreated = fileInfo.CreationTime,
                            DateModified = fileInfo.LastWriteTime
                        };

                        // Try to read metadata if ExifTool is available
                        if (_service.IsExifToolAvailable())
                        {
                            try
                            {
                                var metadata = await _service.ReadMetadata(file);
                                fileMetadata.Title = metadata.ContainsKey("Title") ? metadata["Title"] : string.Empty;
                                fileMetadata.Artist = metadata.ContainsKey("Artist") ? metadata["Artist"] : string.Empty;
                                fileMetadata.Album = metadata.ContainsKey("Album") ? metadata["Album"] : string.Empty;
                                fileMetadata.TagCount = metadata.Count;
                            }
                            catch
                            {
                                // Ignore metadata read errors for individual files
                            }
                        }

                        FolderFiles.Add(fileMetadata);
                        processed++;

                        if (processed % 10 == 0)
                        {
                            FolderStatusMessage = $"Processed {processed}/{files.Count} files...";
                        }
                    }
                    catch
                    {
                        // Skip files that can't be read
                    }
                }

                FolderStatusMessage = $"Scanned {FolderFiles.Count} files";
                (ExportToCsvCommand as RelayCommand)?.RaiseCanExecuteChanged();
                System.Windows.Input.CommandManager.InvalidateRequerySuggested();
            }
            catch (Exception ex)
            {
                FolderStatusMessage = $"Error: {ex.Message}";
            }
            finally
            {
                IsFolderScanning = false;
                (ExportToCsvCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }
        }

        private string[] GetFilterExtensions()
        {
            return SelectedFileFilterIndex switch
            {
                1 => new[] { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".tiff", ".webp" },
                2 => new[] { ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".flv", ".webm" },
                3 => new[] { ".mp3", ".flac", ".wav", ".aac", ".ogg", ".wma", ".m4a" },
                4 => new[] { ".pdf", ".docx", ".doc", ".xlsx", ".xls", ".pptx" },
                _ => Array.Empty<string>()
            };
        }

        private void ExportToCsv()
        {
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Filter = "CSV Files (*.csv)|*.csv",
                FileName = $"metadata_export_{DateTime.Now:yyyyMMdd_HHmmss}.csv",
                Title = "Export Metadata to CSV"
            };

            if (dialog.ShowDialog() == true)
            {
                try
                {
                    using var writer = new StreamWriter(dialog.FileName);
                    writer.WriteLine("File Name,Extension,Size,Title,Artist,Album,Date Created,Date Modified,Tags Count,Full Path");
                    
                    foreach (var file in FolderFiles)
                    {
                        writer.WriteLine($"\"{file.FileName}\",\"{file.Extension}\",\"{file.FileSizeFormatted}\",\"{EscapeCsv(file.Title)}\",\"{EscapeCsv(file.Artist)}\",\"{EscapeCsv(file.Album)}\",\"{file.DateCreated:yyyy-MM-dd HH:mm}\",\"{file.DateModified:yyyy-MM-dd HH:mm}\",{file.TagCount},\"{file.FullPath}\"");
                    }

                    FolderStatusMessage = $"Exported {FolderFiles.Count} files to CSV";
                }
                catch (Exception ex)
                {
                    FolderStatusMessage = $"Export failed: {ex.Message}";
                }
            }
        }

        private static string EscapeCsv(string value)
        {
            return value?.Replace("\"", "\"\"") ?? string.Empty;
        }

        private void OpenSelectedFile()
        {
            if (SelectedFolderFile == null) return;

            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
                {
                    FileName = SelectedFolderFile.FullPath,
                    UseShellExecute = true
                });
            }
            catch (Exception ex)
            {
                FolderStatusMessage = $"Failed to open file: {ex.Message}";
            }
        }
        
        #region Batch Tag Editor
        
        private static readonly string[] AudioExtensions = { ".mp3", ".flac", ".wav", ".aac", ".ogg", ".wma", ".m4a", ".opus" };
        
        private void BatchAddFiles()
        {
            var dialog = new Microsoft.Win32.OpenFileDialog
            {
                Filter = "Audio Files (*.mp3;*.flac;*.wav;*.aac;*.ogg;*.wma;*.m4a;*.opus)|*.mp3;*.flac;*.wav;*.aac;*.ogg;*.wma;*.m4a;*.opus|All Files (*.*)|*.*",
                Title = "Select audio files for batch tag editing",
                Multiselect = true
            };
            
            if (dialog.ShowDialog() == true)
            {
                foreach (var file in dialog.FileNames)
                {
                    if (BatchFiles.Any(f => f.FilePath == file)) continue;
                    var btf = LoadBatchTagFile(file);
                    if (btf != null) BatchFiles.Add(btf);
                }
                BatchStatusMessage = $"Loaded {BatchFiles.Count} files";
            }
        }
        
        private void BatchAddFolder()
        {
            using var dialog = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Select folder containing audio files",
                ShowNewFolderButton = false
            };
            
            if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK)
            {
                var files = Directory.EnumerateFiles(dialog.SelectedPath, "*.*", SearchOption.AllDirectories)
                    .Where(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()));
                    
                int added = 0;
                foreach (var file in files)
                {
                    if (BatchFiles.Any(f => f.FilePath == file)) continue;
                    var btf = LoadBatchTagFile(file);
                    if (btf != null) { BatchFiles.Add(btf); added++; }
                }
                BatchStatusMessage = $"Added {added} files from folder ({BatchFiles.Count} total)";
            }
        }
        
        private BatchTagFile? LoadBatchTagFile(string filePath)
        {
            try
            {
                using var tagFile = TagLib.File.Create(filePath);
                return new BatchTagFile
                {
                    FilePath = filePath,
                    Title = tagFile.Tag.Title ?? string.Empty,
                    Artist = tagFile.Tag.FirstPerformer ?? string.Empty,
                    Album = tagFile.Tag.Album ?? string.Empty,
                    Genre = tagFile.Tag.FirstGenre ?? string.Empty,
                    Year = tagFile.Tag.Year,
                    TrackNumber = tagFile.Tag.Track,
                    Status = "Loaded"
                };
            }
            catch (Exception ex)
            {
                return new BatchTagFile
                {
                    FilePath = filePath,
                    Status = $"Error: {ex.Message}"
                };
            }
        }
        
        private void BatchSetCommonField(string? field)
        {
            if (field == null) return;
            
            foreach (var f in BatchFiles.Where(b => b.IsSelected))
            {
                switch (field)
                {
                    case "Artist": f.Artist = BatchCommonArtist; break;
                    case "Album": f.Album = BatchCommonAlbum; break;
                    case "Genre": f.Genre = BatchCommonGenre; break;
                    case "Year": f.Year = BatchCommonYear; break;
                }
            }
            BatchStatusMessage = $"Applied {field} to {BatchFiles.Count(b => b.IsSelected)} selected files";
        }
        
        private void BatchAutoNumber()
        {
            var selected = BatchFiles.Where(b => b.IsSelected).ToList();
            for (int i = 0; i < selected.Count; i++)
            {
                selected[i].TrackNumber = (uint)(i + 1);
            }
            BatchStatusMessage = $"Auto-numbered {selected.Count} tracks";
        }
        
        private async Task BatchSaveAllAsync()
        {
            IsBatchProcessing = true;
            BatchProgress = 0;
            int saved = 0, failed = 0;
            
            try
            {
                var selectedFiles = BatchFiles.Where(b => b.IsSelected).ToList();
                
                for (int i = 0; i < selectedFiles.Count; i++)
                {
                    var btf = selectedFiles[i];
                    try
                    {
                        await Task.Run(() =>
                        {
                            using var tagFile = TagLib.File.Create(btf.FilePath);
                            tagFile.Tag.Title = string.IsNullOrEmpty(btf.Title) ? null : btf.Title;
                            tagFile.Tag.Performers = string.IsNullOrEmpty(btf.Artist) ? Array.Empty<string>() : new[] { btf.Artist };
                            tagFile.Tag.Album = string.IsNullOrEmpty(btf.Album) ? null : btf.Album;
                            tagFile.Tag.Genres = string.IsNullOrEmpty(btf.Genre) ? Array.Empty<string>() : new[] { btf.Genre };
                            tagFile.Tag.Year = btf.Year;
                            tagFile.Tag.Track = btf.TrackNumber;
                            tagFile.Save();
                        });
                        btf.Status = "✓ Saved";
                        saved++;
                    }
                    catch (Exception ex)
                    {
                        btf.Status = $"✗ {ex.Message}";
                        failed++;
                    }
                    
                    BatchProgress = (int)((i + 1) * 100.0 / selectedFiles.Count);
                }
                
                BatchStatusMessage = $"Saved {saved} files" + (failed > 0 ? $", {failed} failed" : "");
            }
            finally
            {
                IsBatchProcessing = false;
            }
        }
        
        #endregion
    }
}
