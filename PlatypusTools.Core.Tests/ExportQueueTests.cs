using System;
using System.Globalization;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Core.Services.Video;
using PlatypusTools.UI.ViewModels;
using CoreFFmpegService = PlatypusTools.Core.Services.FFmpegService;
using CoreFFprobeService = PlatypusTools.Core.Services.FFprobeService;

namespace PlatypusTools.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class ExportQueueTests
{
    private string _directory;

    [TestInitialize]
    public void SetUp()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"platypus-export-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    [TestCleanup]
    public void CleanUp()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, true);
    }

    [TestMethod]
    public async Task CancelledJobDoesNotOverwriteAndQueueContinues()
    {
        var source = Path.Combine(_directory, "source.mp4");
        var output = Path.Combine(_directory, "existing.mp4");
        File.WriteAllText(source, "source");
        File.WriteAllText(output, "existing");
        var queue = new ExportQueueService("unused-ffmpeg", "unused-ffprobe");
        var cancelled = queue.AddJob(source, output);
        var missing = queue.AddJob(Path.Combine(_directory, "missing.mp4"), Path.Combine(_directory, "missing-output.mp4"));
        var cancelEvents = 0;
        queue.JobStarted += (_, job) =>
        {
            if (job == cancelled) queue.CancelJob(job.Id);
        };
        queue.JobCancelled += (_, _) => cancelEvents++;

        await queue.StartProcessingAsync();

        Assert.AreEqual(ExportJobStatus.Cancelled, cancelled.Status);
        Assert.AreEqual(1, cancelEvents);
        Assert.AreEqual("existing", File.ReadAllText(output));
        Assert.AreEqual(ExportJobStatus.Failed, missing.Status);
        StringAssert.Contains(missing.ErrorMessage, "source file was not found");
    }

    [TestMethod]
    public async Task SourceCannotBeUsedAsOutput()
    {
        var source = Path.Combine(_directory, "source.mp4");
        File.WriteAllText(source, "source");
        var queue = new ExportQueueService("unused-ffmpeg", "unused-ffprobe");
        var job = queue.AddJob(source, source);

        await queue.StartProcessingAsync();

        Assert.AreEqual(ExportJobStatus.Failed, job.Status);
        StringAssert.Contains(job.ErrorMessage, "must not be the source");
        Assert.AreEqual("source", File.ReadAllText(source));
    }

    [TestMethod]
    public async Task InvalidPresetOutputPathsFailWithoutCreatingFiles()
    {
        var source = Path.Combine(_directory, "source.mp4");
        File.WriteAllText(source, "source");
        var queue = new ExportQueueService("unused-ffmpeg", "unused-ffprobe");
        var wrongExtension = queue.AddJob(source, Path.Combine(_directory, "video.mp4"),
            ExportPresets.GetByName("AV1 SVT (Fast)"));
        var missingPattern = queue.AddJob(source, Path.Combine(_directory, "image.png"),
            ExportPresets.GetByName("PNG Sequence"));

        await queue.StartProcessingAsync();

        Assert.AreEqual(ExportJobStatus.Failed, wrongExtension.Status);
        StringAssert.Contains(wrongExtension.ErrorMessage, "requires a .webm output");
        Assert.AreEqual(ExportJobStatus.Failed, missingPattern.Status);
        StringAssert.Contains(missingPattern.ErrorMessage, "numbered pattern");
        Assert.IsFalse(File.Exists(wrongExtension.OutputPath));
        Assert.IsFalse(File.Exists(missingPattern.OutputPath));
    }

    [TestMethod]
    public async Task SvtAv1PresetProducesAndOverwritesPlayableOutput()
    {
        var (ffmpeg, ffprobe) = FindTools();
        var encoders = await CoreFFmpegService.RunAsync("-hide_banner -encoders", ffmpeg);
        Assert.IsTrue(encoders.Success, encoders.StdErr);
        if (!encoders.StdOut.Contains("libsvtav1", StringComparison.Ordinal))
        {
            if (!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("PLATYPUS_TEST_FFMPEG")))
                Assert.Fail("The specified test FFmpeg does not include libsvtav1.");
            Assert.Inconclusive("The available FFmpeg does not include libsvtav1.");
        }

        var source = await CreateSourceAsync(ffmpeg);
        var output = Path.Combine(_directory, "result.webm");
        File.WriteAllText(output, "existing");
        var preset = ExportPresets.GetByName("AV1 SVT (Fast)");
        Assert.IsNotNull(preset);
        var queue = new ExportQueueService(ffmpeg, ffprobe);
        var job = queue.AddJob(source, output, preset);

        await queue.StartProcessingAsync();

        Assert.AreEqual(ExportJobStatus.Completed, job.Status, job.ErrorMessage);
        Assert.IsTrue(new FileInfo(output).Length > 8);
        var probe = await CoreFFmpegService.RunAsync(
            $"-v error -show_entries stream=codec_name -of csv=p=0 \"{output}\"", ffprobe);
        Assert.IsTrue(probe.Success, probe.StdErr);
        StringAssert.Contains(probe.StdOut, "av1");
        StringAssert.Contains(probe.StdOut, "opus");
        Assert.AreEqual(0, Directory.GetDirectories(_directory, ".platypus-export-*").Length);
    }

    [DataTestMethod]
    [DataRow("DNxHR HQ", "dnxhd")]
    [DataRow("ProRes 4444", "prores")]
    [DataRow("H.265 HDR (10-bit)", "hevc")]
    [DataRow("VP9 WebM", "vp9")]
    [DataRow("Animated WebP", "webp")]
    [DataRow("MP3 320kbps", "mp3")]
    [DataRow("EXR Sequence (HDR)", "exr")]
    public async Task BuiltInPresetsProduceExpectedMedia(string presetName, string codec)
    {
        var (ffmpeg, ffprobe) = FindTools();
        var source = await CreateSourceAsync(ffmpeg, 0.12, 320, 180);
        var preset = ExportPresets.GetByName(presetName);
        Assert.IsNotNull(preset);
        var name = preset.IsImageSequence ? "result_%06d" : "result";
        var output = Path.Combine(_directory, $"{name}.{preset.Extension}");
        var queue = new ExportQueueService(ffmpeg, ffprobe);
        var job = queue.AddJob(source, output, preset);

        await queue.StartProcessingAsync();

        Assert.AreEqual(ExportJobStatus.Completed, job.Status, job.ErrorMessage);
        var actualOutput = preset.IsImageSequence
            ? Path.Combine(_directory, $"result_000001.{preset.Extension}")
            : output;
        Assert.IsTrue(File.Exists(actualOutput) && new FileInfo(actualOutput).Length > 0);
        if (codec == "webp")
        {
            var bytes = File.ReadAllBytes(actualOutput);
            Assert.IsTrue(bytes.Length >= 12);
            Assert.AreEqual("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.AreEqual("WEBP", System.Text.Encoding.ASCII.GetString(bytes, 8, 4));
        }
        else
        {
            var probe = await CoreFFmpegService.RunAsync(
                $"-v error -show_entries stream=codec_name -of csv=p=0 \"{actualOutput}\"", ffprobe);
            Assert.IsTrue(probe.Success, probe.StdErr);
            StringAssert.Contains(probe.StdOut, codec);
        }
    }

    [TestMethod]
    public async Task FailurePreservesExistingOutputAndTwoPassAndSequenceCreateFiles()
    {
        var (ffmpeg, ffprobe) = FindTools();
        var source = await CreateSourceAsync(ffmpeg);
        var existing = Path.Combine(_directory, "existing.mp4");
        File.WriteAllText(existing, "original output");
        var badPreset = new ExportPreset { Name = "Invalid", VideoCodec = "no_such_encoder", Container = "mp4" };
        var twoPass = new ExportPreset
        {
            Name = "Two-pass test", VideoCodec = "libx264", AudioCodec = "aac",
            Container = "mp4", VideoBitrate = "300k", TwoPass = true,
            MaxDuration = TimeSpan.FromSeconds(0.2)
        };
        var imagePreset = ExportPresets.GetByName("PNG Sequence");
        Assert.IsNotNull(imagePreset);
        var queue = new ExportQueueService(ffmpeg, ffprobe);
        var failed = queue.AddJob(source, existing, badPreset);
        var encoded = queue.AddJob(source, Path.Combine(_directory, "two-pass.mp4"), twoPass);
        var sequence = queue.AddJob(source, Path.Combine(_directory, "frame_%03d.png"), imagePreset);
        File.WriteAllText(Path.Combine(_directory, "frame_001.png"), "old frame");

        await queue.StartProcessingAsync();

        Assert.AreEqual(ExportJobStatus.Failed, failed.Status);
        StringAssert.Contains(failed.ErrorMessage, "FFmpeg failed");
        Assert.AreEqual("original output", File.ReadAllText(existing));
        Assert.AreEqual(ExportJobStatus.Completed, encoded.Status, encoded.ErrorMessage);
        Assert.AreEqual(2, encoded.PassNumber);
        Assert.IsTrue(new FileInfo(encoded.OutputPath).Length > 0);
        var duration = await CoreFFmpegService.RunAsync(
            $"-v error -show_entries format=duration -of default=nw=1:nk=1 \"{encoded.OutputPath}\"", ffprobe);
        Assert.IsTrue(duration.Success, duration.StdErr);
        Assert.IsTrue(double.TryParse(duration.StdOut.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds));
        Assert.IsTrue(seconds >= 0.1 && seconds <= 0.26, $"Unexpected truncated duration: {seconds}");
        Assert.AreEqual(ExportJobStatus.Completed, sequence.Status, sequence.ErrorMessage);
        var frames = Directory.GetFiles(_directory, "frame_*.png");
        Assert.IsTrue(frames.Length > 1);
        Assert.IsTrue(new FileInfo(Path.Combine(_directory, "frame_001.png")).Length > "old frame".Length);
        Assert.IsTrue(sequence.OutputFileSize > 0);
        Assert.AreEqual(0, Directory.GetDirectories(_directory, ".platypus-export-*").Length);
    }

    [TestMethod]
    public async Task CancellingActiveEncodingPreservesExistingOutput()
    {
        var (ffmpeg, ffprobe) = FindTools();
        var source = await CreateSourceAsync(ffmpeg, 8, 640, 360);
        var output = Path.Combine(_directory, "cancelled.mp4");
        File.WriteAllText(output, "existing");
        var preset = new ExportPreset
        {
            Name = "Slow test", VideoCodec = "libx264", AudioCodec = "aac",
            Container = "mp4", ExtraParams = "-preset veryslow -threads 1"
        };
        var queue = new ExportQueueService(ffmpeg, ffprobe);
        var job = queue.AddJob(source, output, preset);
        var run = queue.StartProcessingAsync();
        try
        {
            var encodingStarted = false;
            for (var attempt = 0; attempt < 400 && !run.IsCompleted; attempt++)
            {
                var staging = Directory.GetDirectories(_directory, ".platypus-export-*");
                if (job.Status == ExportJobStatus.Encoding && staging.Length > 0 &&
                    Directory.GetFiles(Path.Combine(staging[0], "output")).Length > 0)
                {
                    encodingStarted = true;
                    break;
                }
                await Task.Delay(50);
            }
            Assert.IsTrue(encodingStarted, "Encoding did not start before the test timed out.");
            queue.CancelJob(job.Id);
            await run;

            Assert.AreEqual(ExportJobStatus.Cancelled, job.Status);
            Assert.AreEqual("existing", File.ReadAllText(output));
            Assert.AreEqual(0, Directory.GetDirectories(_directory, ".platypus-export-*").Length);
        }
        finally
        {
            queue.StopProcessing();
            await run;
        }
    }

    [TestMethod]
    public void StopCancelsScheduledExportEvenWhenCallbackIsQueued()
    {
        Exception error = null;
        var thread = new Thread(() =>
        {
            var dispatcher = Dispatcher.CurrentDispatcher;
            using var callbackPosted = new ManualResetEventSlim();
            DispatcherHookEventHandler posted = (_, _) => callbackPosted.Set();
            dispatcher.Hooks.OperationPosted += posted;
            try
            {
                var queue = new ExportQueueService("unused-ffmpeg", "unused-ffprobe");
                var job = queue.AddJob(Path.Combine(_directory, "missing.mp4"),
                    Path.Combine(_directory, "output.mp4"));
                var viewModel = new ExportQueueViewModel(queue, dispatcher)
                {
                    IsSchedulingEnabled = true,
                    ScheduledTime = DateTime.Now.AddSeconds(1)
                };
                viewModel.StartProcessing();
                StringAssert.Contains(viewModel.StatusMessage, "Export scheduled");
                Assert.IsTrue(callbackPosted.Wait(TimeSpan.FromSeconds(10)),
                    "The scheduled callback was not posted to the dispatcher.");
                viewModel.StopProcessing();

                var frame = new DispatcherFrame();
                dispatcher.Hooks.OperationPosted -= posted;
                dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle,
                    new Action(() => frame.Continue = false));
                Dispatcher.PushFrame(frame);

                Assert.AreEqual(ExportJobStatus.Queued, job.Status);
            }
            catch (Exception ex)
            {
                error = ex;
            }
            finally
            {
                dispatcher.Hooks.OperationPosted -= posted;
                dispatcher.InvokeShutdown();
            }
        }) { IsBackground = true };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.IsTrue(thread.Join(TimeSpan.FromSeconds(15)), "The dispatcher test timed out.");
        if (error != null) ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static (string Ffmpeg, string Ffprobe) FindTools()
    {
        var configured = Environment.GetEnvironmentVariable("PLATYPUS_TEST_FFMPEG");
        var ffmpeg = string.IsNullOrWhiteSpace(configured) ? CoreFFmpegService.FindFfmpeg() : configured;
        if (string.IsNullOrWhiteSpace(ffmpeg))
            Assert.Inconclusive("FFmpeg is required for this integration test.");
        Assert.IsTrue(File.Exists(ffmpeg), "The test FFmpeg executable does not exist.");
        var sibling = Path.Combine(Path.GetDirectoryName(ffmpeg) ?? "", "ffprobe.exe");
        var ffprobe = File.Exists(sibling) ? sibling : CoreFFprobeService.FindFfprobe();
        if (string.IsNullOrWhiteSpace(ffprobe))
            Assert.Inconclusive("FFprobe is required for this integration test.");
        return (ffmpeg, ffprobe);
    }

    private async Task<string> CreateSourceAsync(string ffmpeg, double duration = 0.4, int width = 128, int height = 72)
    {
        var source = Path.Combine(_directory, "source.mp4");
        var result = await CoreFFmpegService.RunAsync(
            $"-hide_banner -v error -f lavfi -i testsrc2=size={width}x{height}:rate=25 " +
            $"-f lavfi -i sine=frequency=1000:sample_rate=48000 -t {duration.ToString(CultureInfo.InvariantCulture)} " +
            $"-c:v libx264 -preset ultrafast -c:a aac -y \"{source}\"", ffmpeg);
        Assert.IsTrue(result.Success && File.Exists(source), result.StdErr);
        return source;
    }
}
