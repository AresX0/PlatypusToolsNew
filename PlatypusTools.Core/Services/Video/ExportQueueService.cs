using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using PlatypusTools.Core.Models;
using CoreFFmpegService = PlatypusTools.Core.Services.FFmpegService;
using CoreFFprobeService = PlatypusTools.Core.Services.FFprobeService;

namespace PlatypusTools.Core.Services.Video
{
    #region Models

    /// <summary>
    /// Status of an export job.
    /// </summary>
    public enum ExportJobStatus
    {
        Queued,
        Preparing,
        Encoding,
        Completed,
        Failed,
        Cancelled,
        Paused
    }

    /// <summary>
    /// Priority level for export jobs.
    /// </summary>
    public enum ExportPriority
    {
        Low = 0,
        Normal = 1,
        High = 2,
        Critical = 3
    }

    /// <summary>
    /// Represents a single export job in the queue.
    /// </summary>
    public class ExportJob : BindableModel
    {
        private string _id = Guid.NewGuid().ToString();
        private string _name = string.Empty;
        private string _projectPath = string.Empty;
        private string _outputPath = string.Empty;
        private ExportJobStatus _status = ExportJobStatus.Queued;
        private double _progress;
        private string _statusMessage = "Queued";
        private DateTime _createdAt = DateTime.Now;
        private DateTime? _startedAt;
        private DateTime? _completedAt;
        private TimeSpan _estimatedTimeRemaining;
        private long _outputFileSize;
        private ExportPriority _priority = ExportPriority.Normal;
        private string? _errorMessage;
        private ExportPreset? _preset;
        private int _passNumber;
        private int _totalPasses = 1;

        public string Id
        {
            get => _id;
            set { _id = value; OnPropertyChanged(); }
        }

        public string Name
        {
            get => _name;
            set { _name = value; OnPropertyChanged(); }
        }

        public string ProjectPath
        {
            get => _projectPath;
            set { _projectPath = value; OnPropertyChanged(); }
        }

        public string OutputPath
        {
            get => _outputPath;
            set { _outputPath = value; OnPropertyChanged(); }
        }

        public ExportJobStatus Status
        {
            get => _status;
            set { _status = value; OnPropertyChanged(); OnPropertyChanged(nameof(IsActive)); OnPropertyChanged(nameof(CanCancel)); }
        }

        public double Progress
        {
            get => _progress;
            set { _progress = value; OnPropertyChanged(); OnPropertyChanged(nameof(ProgressText)); }
        }

        public string ProgressText => $"{Progress:F1}%";

        public string StatusMessage
        {
            get => _statusMessage;
            set { _statusMessage = value; OnPropertyChanged(); }
        }

        public DateTime CreatedAt
        {
            get => _createdAt;
            set { _createdAt = value; OnPropertyChanged(); }
        }

        public DateTime? StartedAt
        {
            get => _startedAt;
            set { _startedAt = value; OnPropertyChanged(); OnPropertyChanged(nameof(Duration)); }
        }

        public DateTime? CompletedAt
        {
            get => _completedAt;
            set { _completedAt = value; OnPropertyChanged(); OnPropertyChanged(nameof(Duration)); }
        }

        public TimeSpan? Duration => StartedAt.HasValue 
            ? (CompletedAt ?? DateTime.Now) - StartedAt.Value 
            : null;

        public TimeSpan EstimatedTimeRemaining
        {
            get => _estimatedTimeRemaining;
            set { _estimatedTimeRemaining = value; OnPropertyChanged(); OnPropertyChanged(nameof(ETAText)); }
        }

        public string ETAText => EstimatedTimeRemaining.TotalSeconds > 0 
            ? $"ETA: {EstimatedTimeRemaining:hh\\:mm\\:ss}" 
            : "";

        public long OutputFileSize
        {
            get => _outputFileSize;
            set { _outputFileSize = value; OnPropertyChanged(); OnPropertyChanged(nameof(OutputFileSizeText)); }
        }

        public string OutputFileSizeText => OutputFileSize > 0 
            ? FormatFileSize(OutputFileSize) 
            : "-";

        public ExportPriority Priority
        {
            get => _priority;
            set { _priority = value; OnPropertyChanged(); }
        }

        public string? ErrorMessage
        {
            get => _errorMessage;
            set { _errorMessage = value; OnPropertyChanged(); }
        }

        public ExportPreset? Preset
        {
            get => _preset;
            set { _preset = value; OnPropertyChanged(); OnPropertyChanged(nameof(PresetName)); }
        }

        public string PresetName => Preset?.Name ?? "Custom";

        public int PassNumber
        {
            get => _passNumber;
            set { _passNumber = value; OnPropertyChanged(); OnPropertyChanged(nameof(PassText)); }
        }

        public int TotalPasses
        {
            get => _totalPasses;
            set { _totalPasses = value; OnPropertyChanged(); OnPropertyChanged(nameof(PassText)); }
        }

        public string PassText => TotalPasses > 1 ? $"Pass {PassNumber}/{TotalPasses}" : "";

        public bool IsActive => Status == ExportJobStatus.Preparing || Status == ExportJobStatus.Encoding;
        public bool CanCancel => Status == ExportJobStatus.Queued || Status == ExportJobStatus.Preparing || Status == ExportJobStatus.Encoding;

        private static string FormatFileSize(long bytes)
        {
            string[] sizes = { "B", "KB", "MB", "GB", "TB" };
            int order = 0;
            double size = bytes;
            while (size >= 1024 && order < sizes.Length - 1)
            {
                order++;
                size /= 1024;
            }
            return $"{size:0.##} {sizes[order]}";
        }
    }

    #endregion

    /// <summary>
    /// Service for managing export queue with batch rendering support.
    /// </summary>
    public class ExportQueueService : BindableModel
    {
        private static readonly Lazy<ExportQueueService> _instance = new(() => new ExportQueueService());
        public static ExportQueueService Instance => _instance.Value;

        private readonly ObservableCollection<ExportJob> _queue = new();
        private readonly List<ExportPreset> _presets = new();
        private readonly string? _ffmpegPath;
        private readonly string? _ffprobePath;
        private CancellationTokenSource? _cts;
        private CancellationTokenSource? _activeJobCts;
        private string? _activeJobId;
        private bool _isProcessing;
        private int _maxConcurrentJobs = 1;
        private readonly object _lock = new();

        public event EventHandler<ExportJob>? JobStarted;
        public event EventHandler<ExportJob>? JobCompleted;
        public event EventHandler<ExportJob>? JobFailed;
        public event EventHandler<ExportJob>? JobCancelled;
        public event EventHandler<double>? ProgressChanged;
        public event EventHandler? QueueCompleted;

        /// <summary>
        /// Creates a queue with optional explicit paths to FFmpeg and ffprobe.
        /// </summary>
        public ExportQueueService(string? ffmpegPath = null, string? ffprobePath = null)
        {
            _ffmpegPath = ffmpegPath;
            _ffprobePath = ffprobePath;
            LoadBuiltInPresets();
        }

        #region Properties

        public ObservableCollection<ExportJob> Queue => _queue;

        public IReadOnlyList<ExportPreset> Presets => _presets.AsReadOnly();

        public bool IsProcessing
        {
            get => _isProcessing;
            private set
            {
                if (_isProcessing != value)
                {
                    _isProcessing = value;
                    OnPropertyChanged();
                    OnPropertyChanged(nameof(CanStartProcessing));
                    OnPropertyChanged(nameof(CanPauseProcessing));
                }
            }
        }

        public int MaxConcurrentJobs
        {
            get => _maxConcurrentJobs;
            set
            {
                if (_maxConcurrentJobs != value && value >= 1)
                {
                    _maxConcurrentJobs = value;
                    OnPropertyChanged();
                }
            }
        }

        public int TotalJobs => _queue.Count;
        public int CompletedJobs => _queue.Count(j => j.Status == ExportJobStatus.Completed);
        public int FailedJobs => _queue.Count(j => j.Status == ExportJobStatus.Failed);
        public int PendingJobs => _queue.Count(j => j.Status == ExportJobStatus.Queued);
        public int ActiveJobs => _queue.Count(j => j.IsActive);

        public double OverallProgress
        {
            get
            {
                if (TotalJobs == 0) return 0;
                var completed = _queue.Where(j => j.Status == ExportJobStatus.Completed).Count();
                var active = _queue.Where(j => j.IsActive).Sum(j => j.Progress / 100.0);
                return ((completed + active) / TotalJobs) * 100;
            }
        }

        public bool CanStartProcessing => !IsProcessing && PendingJobs > 0;
        public bool CanPauseProcessing => IsProcessing;

        #endregion

        #region Queue Management

        /// <summary>
        /// Adds a job to the export queue.
        /// </summary>
        public ExportJob AddJob(string projectPath, string outputPath, ExportPreset? preset = null, ExportPriority priority = ExportPriority.Normal)
        {
            var job = new ExportJob
            {
                Name = Path.GetFileNameWithoutExtension(outputPath),
                ProjectPath = projectPath,
                OutputPath = outputPath,
                Preset = preset,
                Priority = priority,
                TotalPasses = preset?.TwoPass == true ? 2 : 1
            };

            lock (_lock)
            {
                // Insert based on priority
                var insertIndex = _queue.Count;
                for (int i = 0; i < _queue.Count; i++)
                {
                    if (_queue[i].Status == ExportJobStatus.Queued && _queue[i].Priority < priority)
                    {
                        insertIndex = i;
                        break;
                    }
                }
                _queue.Insert(insertIndex, job);
            }

            OnPropertyChanged(nameof(TotalJobs));
            OnPropertyChanged(nameof(PendingJobs));
            return job;
        }

        /// <summary>
        /// Removes a job from the queue.
        /// </summary>
        public bool RemoveJob(string jobId)
        {
            lock (_lock)
            {
                var job = _queue.FirstOrDefault(j => j.Id == jobId);
                if (job != null && !job.IsActive)
                {
                    _queue.Remove(job);
                    OnPropertyChanged(nameof(TotalJobs));
                    OnPropertyChanged(nameof(PendingJobs));
                    return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Clears completed and failed jobs from the queue.
        /// </summary>
        public void ClearFinishedJobs()
        {
            lock (_lock)
            {
                var toRemove = _queue.Where(j => 
                    j.Status == ExportJobStatus.Completed || 
                    j.Status == ExportJobStatus.Failed || 
                    j.Status == ExportJobStatus.Cancelled).ToList();
                
                foreach (var job in toRemove)
                    _queue.Remove(job);
            }

            OnPropertyChanged(nameof(TotalJobs));
            OnPropertyChanged(nameof(CompletedJobs));
            OnPropertyChanged(nameof(FailedJobs));
        }

        /// <summary>
        /// Moves a job up in the queue.
        /// </summary>
        public void MoveJobUp(string jobId)
        {
            lock (_lock)
            {
                var index = _queue.ToList().FindIndex(j => j.Id == jobId);
                if (index > 0 && _queue[index].Status == ExportJobStatus.Queued)
                {
                    var job = _queue[index];
                    _queue.RemoveAt(index);
                    _queue.Insert(index - 1, job);
                }
            }
        }

        /// <summary>
        /// Moves a job down in the queue.
        /// </summary>
        public void MoveJobDown(string jobId)
        {
            lock (_lock)
            {
                var index = _queue.ToList().FindIndex(j => j.Id == jobId);
                if (index >= 0 && index < _queue.Count - 1 && _queue[index].Status == ExportJobStatus.Queued)
                {
                    var job = _queue[index];
                    _queue.RemoveAt(index);
                    _queue.Insert(index + 1, job);
                }
            }
        }

        #endregion

        #region Processing

        /// <summary>
        /// Starts processing the export queue.
        /// </summary>
        public async Task StartProcessingAsync()
        {
            if (IsProcessing) return;

            IsProcessing = true;
            using var queueCts = new CancellationTokenSource();
            _cts = queueCts;

            try
            {
                while (PendingJobs > 0 && !queueCts.Token.IsCancellationRequested)
                {
                    // Get next job (highest priority first)
                    ExportJob? nextJob;
                    lock (_lock)
                    {
                        nextJob = _queue
                            .Where(j => j.Status == ExportJobStatus.Queued)
                            .OrderByDescending(j => j.Priority)
                            .ThenBy(j => j.CreatedAt)
                            .FirstOrDefault();
                    }

                    if (nextJob == null) break;

                    await ProcessJobAsync(nextJob, queueCts.Token);
                }
            }
            catch (OperationCanceledException)
            {
                // Processing was cancelled
            }
            finally
            {
                _cts = null;
                IsProcessing = false;
                QueueCompleted?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// Stops processing the queue.
        /// </summary>
        public void StopProcessing()
        {
            _cts?.Cancel();
        }

        /// <summary>
        /// Cancels a specific job.
        /// </summary>
        public void CancelJob(string jobId)
        {
            ExportJob? cancelled = null;
            lock (_lock)
            {
                var job = _queue.FirstOrDefault(j => j.Id == jobId);
                if (job != null && job.CanCancel)
                {
                    job.Status = ExportJobStatus.Cancelled;
                    job.StatusMessage = "Cancelled by user";
                    job.CompletedAt = DateTime.Now;
                    if (_activeJobId == job.Id)
                        _activeJobCts?.Cancel();
                    cancelled = job;
                }
            }
            if (cancelled != null)
            {
                OnPropertyChanged(nameof(PendingJobs));
                OnPropertyChanged(nameof(ActiveJobs));
                JobCancelled?.Invoke(this, cancelled);
            }
        }

        private async Task ProcessJobAsync(ExportJob job, CancellationToken cancellationToken)
        {
            using var jobCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            lock (_lock)
            {
                if (job.Status != ExportJobStatus.Queued) return;
                _activeJobId = job.Id;
                _activeJobCts = jobCts;
                job.Status = ExportJobStatus.Preparing;
                job.StatusMessage = "Preparing...";
                job.StartedAt = DateTime.Now;
            }

            string? stagingDirectory = null;
            try
            {
                JobStarted?.Invoke(this, job);
                jobCts.Token.ThrowIfCancellationRequested();

                var source = Path.GetFullPath(job.ProjectPath);
                if (!File.Exists(source))
                    throw new FileNotFoundException("The export source file was not found.", source);

                var preset = job.Preset ?? ExportPresets.GetByName("Default")
                    ?? throw new InvalidOperationException("The default export preset is unavailable.");
                var output = Path.GetFullPath(job.OutputPath);
                if (!Path.GetExtension(output).Equals($".{preset.Extension}", StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"The {preset.Name} preset requires a .{preset.Extension} output file.");
                if (string.Equals(source, output, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("The export output must not be the source file.");
                if (preset.IsImageSequence &&
                    Regex.Matches(Path.GetFileName(output), @"%(?:0[1-9]\d*)?d").Count != 1)
                    throw new InvalidOperationException("Image sequence output must contain one numbered pattern, such as %06d.");
                if (preset.MaxDuration.HasValue && preset.MaxDuration.Value <= TimeSpan.Zero)
                    throw new InvalidOperationException("The preset's maximum duration must be positive.");

                var outputDirectory = Path.GetDirectoryName(output);
                if (string.IsNullOrEmpty(outputDirectory) || !Directory.Exists(outputDirectory))
                    throw new DirectoryNotFoundException("The export output directory does not exist.");

                var bundledFfmpeg = CoreFFmpegService.BundledToolPath("ffmpeg.exe");
                var ffmpeg = _ffmpegPath ?? (File.Exists(bundledFfmpeg)
                    ? bundledFfmpeg
                    : CoreFFmpegService.FindFfmpeg());
                if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
                    throw new InvalidOperationException("FFmpeg was not found. Install the bundled tools or configure an executable path.");

                var ffprobe = _ffprobePath;
                if (ffprobe == null)
                {
                    var sibling = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
                    ffprobe = File.Exists(sibling) ? sibling : CoreFFprobeService.FindFfprobe();
                }
                if (string.IsNullOrWhiteSpace(ffprobe) || !File.Exists(ffprobe))
                    throw new InvalidOperationException("FFprobe was not found. Install the bundled tools or configure an executable path.");

                var input = await ProbeInputAsync(source, ffprobe, jobCts.Token);
                if (!string.IsNullOrEmpty(preset.VideoCodec) && (!input.HasVideo || input.Width < 2 || input.Height < 2))
                    throw new InvalidOperationException("The source does not contain a video stream with valid dimensions.");
                if (string.IsNullOrEmpty(preset.VideoCodec) && !string.IsNullOrEmpty(preset.AudioCodec) && !input.HasAudio)
                    throw new InvalidOperationException("The source does not contain an audio stream.");

                var duration = input.Duration;
                if (preset.MaxDuration.HasValue &&
                    (duration <= TimeSpan.Zero || preset.MaxDuration.Value < duration))
                    duration = preset.MaxDuration.Value;

                stagingDirectory = Path.Combine(outputDirectory, $".platypus-export-{Guid.NewGuid():N}");
                var stagingOutputDirectory = Path.Combine(stagingDirectory, "output");
                Directory.CreateDirectory(stagingOutputDirectory);
                var stagingOutput = Path.Combine(stagingOutputDirectory, Path.GetFileName(output));
                var passLog = Path.Combine(stagingDirectory, "pass");
                job.TotalPasses = preset.TwoPass ? 2 : 1;
                job.Status = ExportJobStatus.Encoding;

                for (int pass = 1; pass <= job.TotalPasses; pass++)
                {
                    jobCts.Token.ThrowIfCancellationRequested();
                    job.PassNumber = pass;
                    job.StatusMessage = job.TotalPasses > 1 
                        ? $"Encoding (Pass {pass}/{job.TotalPasses})..."
                        : "Encoding...";

                    var currentPass = pass;
                    var progress = new Progress<string>(line =>
                    {
                        if (job.Status != ExportJobStatus.Encoding || job.PassNumber != currentPass ||
                            !line.StartsWith("out_time=", StringComparison.OrdinalIgnoreCase))
                            return;
                        var fraction = Services.FFmpegProgressParser.ParseProgressLine(line, duration);
                        if (!fraction.HasValue) return;
                        job.Progress = Math.Clamp(((currentPass - 1 + fraction.Value) / job.TotalPasses) * 100, 0, 99.9);
                        if (job.Progress >= 0.1 && job.StartedAt.HasValue)
                        {
                            var elapsed = DateTime.Now - job.StartedAt.Value;
                            var estimatedTotal = TimeSpan.FromTicks((long)(elapsed.Ticks / (job.Progress / 100.0)));
                            job.EstimatedTimeRemaining = estimatedTotal - elapsed;
                        }
                        OnPropertyChanged(nameof(OverallProgress));
                        ProgressChanged?.Invoke(this, OverallProgress);
                    });
                    var firstPass = preset.TwoPass && pass == 1;
                    var options = "-progress pipe:1 -nostats";
                    if (preset.IsImageSequence) options += " -start_number 1";
                    if (preset.TwoPass)
                        options += $" -pass {pass} -passlogfile \"{passLog}\"";
                    if (firstPass) options += " -an -f null";

                    var target = firstPass ? "NUL" : stagingOutput;
                    var args = $"-hide_banner -loglevel error -nostdin -i \"{source}\" " +
                        preset.BuildFFmpegArgs(input.Width, input.Height, target, options);
                    var result = await CoreFFmpegService.RunAsync(
                        args, ffmpeg, progress, jobCts.Token, Timeout.Infinite);
                    jobCts.Token.ThrowIfCancellationRequested();
                    if (!result.Success)
                        throw new InvalidOperationException(FormatProcessError("FFmpeg", result));
                }

                var files = Directory.GetFiles(stagingOutputDirectory);
                if (files.Length == 0 || files.Any(file => new FileInfo(file).Length == 0))
                    throw new InvalidOperationException("FFmpeg did not create a valid output file.");
                if (!preset.IsImageSequence && (files.Length != 1 || !File.Exists(stagingOutput)))
                    throw new InvalidOperationException("FFmpeg did not create the expected output file.");
                if (files.Any(file => string.Equals(source,
                    Path.Combine(outputDirectory, Path.GetFileName(file)), StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException("An export output would overwrite the source file.");

                var outputSize = files.Sum(file => new FileInfo(file).Length);
                lock (_lock)
                {
                    jobCts.Token.ThrowIfCancellationRequested();
                    foreach (var file in files)
                        File.Move(file, Path.Combine(outputDirectory, Path.GetFileName(file)), true);
                    job.OutputFileSize = outputSize;
                    job.Status = ExportJobStatus.Completed;
                    job.StatusMessage = "Completed";
                    job.CompletedAt = DateTime.Now;
                    job.Progress = 100;
                    job.EstimatedTimeRemaining = TimeSpan.Zero;
                }
                JobCompleted?.Invoke(this, job);
            }
            catch (OperationCanceledException)
            {
                if (job.Status != ExportJobStatus.Cancelled)
                {
                    job.Status = ExportJobStatus.Cancelled;
                    job.StatusMessage = "Cancelled";
                    job.CompletedAt = DateTime.Now;
                    JobCancelled?.Invoke(this, job);
                }
            }
            catch (Exception ex)
            {
                job.Status = ExportJobStatus.Failed;
                job.StatusMessage = "Failed";
                job.ErrorMessage = ex.Message;
                job.CompletedAt = DateTime.Now;
                JobFailed?.Invoke(this, job);
            }
            finally
            {
                lock (_lock)
                {
                    _activeJobCts = null;
                    _activeJobId = null;
                }
                if (stagingDirectory != null && Directory.Exists(stagingDirectory))
                {
                    try { Directory.Delete(stagingDirectory, true); }
                    catch (IOException ex) { Services.ServiceLogger.Log($"[ExportQueue] Could not clean temporary files: {ex.Message}"); }
                    catch (UnauthorizedAccessException ex) { Services.ServiceLogger.Log($"[ExportQueue] Could not clean temporary files: {ex.Message}"); }
                }
            }

            OnPropertyChanged(nameof(CompletedJobs));
            OnPropertyChanged(nameof(FailedJobs));
            OnPropertyChanged(nameof(PendingJobs));
            OnPropertyChanged(nameof(ActiveJobs));
        }

        private static async Task<(int Width, int Height, TimeSpan Duration, bool HasVideo, bool HasAudio)> ProbeInputAsync(
            string source, string ffprobe, CancellationToken cancellationToken)
        {
            var args = $"-v error -show_entries format=duration:stream=codec_type,width,height -of json \"{source}\"";
            var result = await CoreFFmpegService.RunAsync(args, ffprobe, null, cancellationToken, 30000);
            cancellationToken.ThrowIfCancellationRequested();
            if (!result.Success)
                throw new InvalidOperationException(FormatProcessError("FFprobe", result));

            using var document = JsonDocument.Parse(result.StdOut);
            if (!document.RootElement.TryGetProperty("streams", out var streams) || streams.ValueKind != JsonValueKind.Array)
                throw new InvalidOperationException("FFprobe did not return media streams.");

            var width = 0;
            var height = 0;
            var hasVideo = false;
            var hasAudio = false;
            foreach (var stream in streams.EnumerateArray())
            {
                if (!stream.TryGetProperty("codec_type", out var type)) continue;
                if (type.GetString() == "audio") hasAudio = true;
                if (type.GetString() != "video" || hasVideo) continue;
                hasVideo = true;
                if (stream.TryGetProperty("width", out var w)) w.TryGetInt32(out width);
                if (stream.TryGetProperty("height", out var h)) h.TryGetInt32(out height);
            }

            var duration = TimeSpan.Zero;
            if (document.RootElement.TryGetProperty("format", out var format) &&
                format.TryGetProperty("duration", out var value) &&
                double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) &&
                seconds > 0 && seconds < TimeSpan.MaxValue.TotalSeconds)
                duration = TimeSpan.FromSeconds(seconds);
            return (width, height, duration, hasVideo, hasAudio);
        }

        private static string FormatProcessError(string name, Services.FFmpegResult result)
        {
            var details = result.StdErr.Trim();
            if (details.Length > 3000) details = details[^3000..];
            return $"{name} failed (exit code {result.ExitCode}). {details}";
        }

        #endregion

        #region Presets

        private void LoadBuiltInPresets()
        {
            _presets.AddRange(ExportPresets.GetAll());
        }

        /// <summary>
        /// Adds a custom preset.
        /// </summary>
        public void AddPreset(ExportPreset preset)
        {
            _presets.Add(preset);
        }

        /// <summary>
        /// Removes a custom preset.
        /// </summary>
        public bool RemovePreset(string presetName)
        {
            var preset = _presets.FirstOrDefault(p => p.Name == presetName);
            if (preset != null)
            {
                _presets.Remove(preset);
                return true;
            }
            return false;
        }

        /// <summary>
        /// Gets presets by category.
        /// </summary>
        public IEnumerable<ExportPreset> GetPresetsByCategory(ExportCategory category)
        {
            return _presets.Where(p => p.Category == category);
        }

        /// <summary>
        /// Gets all preset categories.
        /// </summary>
        public IEnumerable<ExportCategory> GetPresetCategories()
        {
            return _presets.Select(p => p.Category).Distinct().OrderBy(c => c);
        }

        #endregion
    }
}
