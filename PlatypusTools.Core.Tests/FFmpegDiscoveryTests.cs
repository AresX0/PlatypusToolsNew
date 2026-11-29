using System;
using System.IO;
using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using FFprobeService = PlatypusTools.Core.Services.FFprobeService;
using SimpleVideoExporter = PlatypusTools.Core.Services.Video.SimpleVideoExporter;

namespace PlatypusTools.Core.Tests;

[TestClass]
[DoNotParallelize]
public sealed class FFmpegDiscoveryTests
{
    [TestMethod]
    public void FfprobeFindsNestedToolsAndPreservesExplicitFlatOverride()
    {
        var root = Path.Combine(Path.GetTempPath(), $"platypus-ffprobe-test-{Guid.NewGuid():N}");
        var nested = Path.Combine(root, "ffmpeg", "ffprobe.exe");
        var flat = Path.Combine(root, "ffprobe.exe");
        Directory.CreateDirectory(Path.GetDirectoryName(nested)!);
        try
        {
            CreateEmptyFile(nested);
            Assert.AreEqual(nested, FFprobeService.FindFfprobe(root));

            CreateEmptyFile(flat);
            Assert.AreEqual(flat, FFprobeService.FindFfprobe(root));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void BundledToolsArePreferredForProbingAndEditorExport()
    {
        var tools = Path.Combine(AppContext.BaseDirectory, "Tools");
        var bundledDirectory = Path.Combine(tools, "ffmpeg");
        var flatFfprobe = Path.Combine(tools, "ffprobe.exe");
        if (Directory.Exists(bundledDirectory) || File.Exists(flatFfprobe))
            Assert.Inconclusive("This test requires an isolated output directory without bundled tools.");

        var toolsAlreadyExisted = Directory.Exists(tools);
        var scratch = Path.Combine(Path.GetTempPath(), $"platypus-ffmpeg-path-test-{Guid.NewGuid():N}");
        var bundledFfmpeg = Path.Combine(bundledDirectory, "ffmpeg.exe");
        var bundledFfprobe = Path.Combine(bundledDirectory, "ffprobe.exe");
        var pathFfprobe = Path.Combine(scratch, "ffprobe.exe");
        var savedPath = Environment.GetEnvironmentVariable("PATH");
        var createdFfmpeg = false;
        var createdFfprobe = false;
        var createdFlatFfprobe = false;
        Directory.CreateDirectory(bundledDirectory);
        Directory.CreateDirectory(scratch);
        try
        {
            CreateEmptyFile(bundledFfmpeg);
            createdFfmpeg = true;
            CreateEmptyFile(bundledFfprobe);
            createdFfprobe = true;
            CreateEmptyFile(pathFfprobe);
            Environment.SetEnvironmentVariable("PATH", scratch);

            Assert.AreEqual(bundledFfprobe, FFprobeService.FindFfprobe());
            var findExporterFfmpeg = typeof(SimpleVideoExporter).GetMethod(
                "FindFFmpeg", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(findExporterFfmpeg);
            Assert.AreEqual(bundledFfmpeg, findExporterFfmpeg.Invoke(null, null));

            CreateEmptyFile(flatFfprobe);
            createdFlatFfprobe = true;
            Assert.AreEqual(flatFfprobe, FFprobeService.FindFfprobe());
            File.Delete(flatFfprobe);
            createdFlatFfprobe = false;
            File.Delete(bundledFfprobe);
            createdFfprobe = false;
            Assert.AreEqual(pathFfprobe, FFprobeService.FindFfprobe());
        }
        finally
        {
            Environment.SetEnvironmentVariable("PATH", savedPath);
            if (createdFfmpeg) File.Delete(bundledFfmpeg);
            if (createdFfprobe) File.Delete(bundledFfprobe);
            if (createdFlatFfprobe) File.Delete(flatFfprobe);
            Directory.Delete(bundledDirectory);
            if (!toolsAlreadyExisted)
                Directory.Delete(tools);
            Directory.Delete(scratch, true);
        }
    }

    private static void CreateEmptyFile(string path)
    {
        using var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write);
    }
}
