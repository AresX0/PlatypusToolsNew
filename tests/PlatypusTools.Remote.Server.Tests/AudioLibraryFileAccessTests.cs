using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Core.Models.Remote;
using PlatypusTools.Remote.Server.Services;

namespace PlatypusTools.Remote.Server.Tests;

[TestClass]
public sealed class AudioLibraryFileAccessTests
{
    [TestMethod]
    public async Task OpensSupportedFileInsideConfiguredLibrary()
    {
        using var fixture = new AudioFixture();
        var file = Path.Combine(fixture.Root, "song.MP3");
        await File.WriteAllBytesAsync(file, [1, 2, 3]);

        var result = await AudioLibraryFileAccess.TryOpenAsync(
            file,
            new StubAudioService(fixture.Root),
            NullLogger.Instance);

        Assert.IsNotNull(result);
        Assert.AreEqual("audio/mpeg", result.Value.ContentType);
        await result.Value.Stream.DisposeAsync();
    }

    [TestMethod]
    public async Task RejectsTraversalAndFilesOutsideConfiguredLibrary()
    {
        using var fixture = new AudioFixture();
        var outside = Path.Combine(fixture.Parent, "outside.mp3");
        await File.WriteAllBytesAsync(outside, [1, 2, 3]);

        var traversal = await AudioLibraryFileAccess.TryOpenAsync(
            Path.Combine(fixture.Root, "..", "outside.mp3"),
            new StubAudioService(fixture.Root),
            NullLogger.Instance);
        var absoluteOutside = await AudioLibraryFileAccess.TryOpenAsync(
            outside,
            new StubAudioService(fixture.Root),
            NullLogger.Instance);

        Assert.IsNull(traversal);
        Assert.IsNull(absoluteOutside);
    }

    [TestMethod]
    public async Task RejectsUnsupportedMediaTypes()
    {
        using var fixture = new AudioFixture();
        var file = Path.Combine(fixture.Root, "document.txt");
        await File.WriteAllTextAsync(file, "not audio");

        var result = await AudioLibraryFileAccess.TryOpenAsync(
            file,
            new StubAudioService(fixture.Root),
            NullLogger.Instance);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task RejectsLinkInsideLibraryThatTargetsOutside()
    {
        using var fixture = new AudioFixture();
        var outside = Path.Combine(fixture.Parent, "outside");
        Directory.CreateDirectory(outside);
        await File.WriteAllBytesAsync(Path.Combine(outside, "song.mp3"), [1, 2, 3]);

        var link = Path.Combine(fixture.Root, "linked");
        try
        {
            Directory.CreateSymbolicLink(link, outside);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or PlatformNotSupportedException)
        {
            Assert.Inconclusive($"Symbolic links are unavailable in this test environment: {ex.Message}");
        }

        var result = await AudioLibraryFileAccess.TryOpenAsync(
            Path.Combine(link, "song.mp3"),
            new StubAudioService(fixture.Root),
            NullLogger.Instance);

        Assert.IsNull(result);
    }

    [TestMethod]
    public async Task RejectsWindowsJunctionInsideLibraryThatTargetsOutside()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows junctions are only available on Windows.");

        using var fixture = new AudioFixture();
        var outside = Path.Combine(fixture.Parent, "outside");
        Directory.CreateDirectory(outside);
        await File.WriteAllBytesAsync(Path.Combine(outside, "song.mp3"), [1, 2, 3]);
        var link = Path.Combine(fixture.Root, "linked");
        using var process = Process.Start(new ProcessStartInfo
        {
            FileName = "cmd.exe",
            Arguments = $"/c mklink /J \"{link}\" \"{outside}\"",
            UseShellExecute = false,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("Could not start junction creation.");
        await process.WaitForExitAsync();
        Assert.AreEqual(0, process.ExitCode, "Could not create a test junction.");

        try
        {
            var result = await AudioLibraryFileAccess.TryOpenAsync(
                Path.Combine(link, "song.mp3"),
                new StubAudioService(fixture.Root),
                NullLogger.Instance);
            Assert.IsNull(result);
        }
        finally
        {
            if (Directory.Exists(link))
                Directory.Delete(link);
        }
    }

    private sealed class AudioFixture : IDisposable
    {
        public string Parent { get; } = Path.Combine(
            AppContext.BaseDirectory,
            "audio-library-test-data",
            Guid.NewGuid().ToString("N"));
        public string Root => Path.Combine(Parent, "library");

        public AudioFixture()
        {
            Directory.CreateDirectory(Root);
        }

        public void Dispose()
        {
            if (Directory.Exists(Parent))
                Directory.Delete(Parent, recursive: true);
        }
    }

    private sealed class StubAudioService(string libraryRoot) : IRemoteAudioService
    {
        public Task PlayAsync() => Task.CompletedTask;
        public Task PauseAsync() => Task.CompletedTask;
        public Task StopAsync() => Task.CompletedTask;
        public Task NextTrackAsync() => Task.CompletedTask;
        public Task PreviousTrackAsync() => Task.CompletedTask;
        public Task SeekAsync(double position) => Task.CompletedTask;
        public Task SetVolumeAsync(double volume) => Task.CompletedTask;
        public Task<NowPlayingDto> GetNowPlayingAsync() => Task.FromResult(new NowPlayingDto());
        public Task<IReadOnlyList<QueueItemDto>> GetQueueAsync() =>
            Task.FromResult<IReadOnlyList<QueueItemDto>>(Array.Empty<QueueItemDto>());
        public Task ClearQueueAsync() => Task.CompletedTask;
        public Task ShuffleQueueAsync() => Task.CompletedTask;
        public Task RemoveFromQueueAsync(int index) => Task.CompletedTask;
        public Task PlayQueueItemAsync(int index) => Task.CompletedTask;
        public Task AddToQueueAsync(string path) => Task.CompletedTask;
        public Task<IReadOnlyList<LibraryFolderDto>> GetLibraryFoldersAsync() =>
            Task.FromResult<IReadOnlyList<LibraryFolderDto>>(
                [new LibraryFolderDto { Path = libraryRoot, Name = "Test Library" }]);
        public Task<IReadOnlyList<LibraryFileDto>> GetLibraryFilesAsync(string path) =>
            Task.FromResult<IReadOnlyList<LibraryFileDto>>(Array.Empty<LibraryFileDto>());
        public Task PlayFileAsync(string path) => Task.CompletedTask;
    }
}
