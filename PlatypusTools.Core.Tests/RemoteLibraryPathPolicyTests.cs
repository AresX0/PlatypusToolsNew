using System;
using System.Diagnostics;
using System.IO;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.UI.Services.RemoteServer;

namespace PlatypusTools.Core.Tests;

[TestClass]
public class RemoteLibraryPathPolicyTests
{
    [TestMethod]
    public void AllowsFilesInConfiguredRootAndRejectsTraversalAndSiblingPrefixes()
    {
        var parent = Path.Combine(Path.GetTempPath(), "PlatypusRemotePathTests-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "library");
        var sibling = Path.Combine(parent, "library-other");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(sibling);
        try
        {
            var allowed = Path.Combine(root, "track.mp3");
            var outside = Path.Combine(sibling, "private.mp3");
            File.WriteAllText(allowed, "audio");
            File.WriteAllText(outside, "private");

            Assert.IsTrue(RemoteLibraryPathPolicy.IsWithinRoots(allowed, new[] { root }));
            Assert.IsTrue(RemoteLibraryPathPolicy.IsWithinRoots(root, new[] { root }));
            Assert.IsFalse(RemoteLibraryPathPolicy.IsWithinRoots(outside, new[] { root }));
            Assert.IsFalse(RemoteLibraryPathPolicy.IsWithinRoots(
                Path.Combine(root, "..", "library-other", "private.mp3"), new[] { root }));
            Assert.IsFalse(RemoteLibraryPathPolicy.IsWithinRoots("track.mp3", new[] { root }));
        }
        finally
        {
            Directory.Delete(parent, true);
        }
    }

    [TestMethod]
    public void RejectsSymbolicLinksWithinLibrary()
    {
        var parent = Path.Combine(Path.GetTempPath(), "PlatypusRemotePathTests-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "library");
        var outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(Path.Combine(outside, "private.mp3"), "private");
            var link = Path.Combine(root, "link");
            try
            {
                Directory.CreateSymbolicLink(link, outside);
            }
            catch (UnauthorizedAccessException)
            {
                Assert.Inconclusive("Creating symbolic links requires Windows developer mode or elevated privileges.");
            }
            catch (IOException ex) when (OperatingSystem.IsWindows() && ex.HResult == unchecked((int)0x80070522))
            {
                Assert.Inconclusive("Creating symbolic links requires Windows developer mode or elevated privileges.");
            }

            Assert.IsFalse(RemoteLibraryPathPolicy.IsWithinRoots(Path.Combine(link, "private.mp3"), new[] { root }));
        }
        finally
        {
            Directory.Delete(parent, true);
        }
    }

    [TestMethod]
    public void RejectsWindowsJunctionsWithinLibrary()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows junctions are only available on Windows.");

        var parent = Path.Combine(Path.GetTempPath(), "PlatypusRemotePathTests-" + Guid.NewGuid().ToString("N"));
        var root = Path.Combine(parent, "library");
        var outside = Path.Combine(parent, "outside");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(outside);
        try
        {
            File.WriteAllText(Path.Combine(outside, "private.mp3"), "private");
            var link = Path.Combine(root, "link");
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c mklink /J \"{link}\" \"{outside}\"",
                UseShellExecute = false,
                CreateNoWindow = true
            }) ?? throw new InvalidOperationException("Could not start junction creation.");
            process.WaitForExit();
            Assert.AreEqual(0, process.ExitCode, "Could not create a test junction.");

            Assert.IsFalse(RemoteLibraryPathPolicy.IsWithinRoots(Path.Combine(link, "private.mp3"), new[] { root }));
        }
        finally
        {
            var link = Path.Combine(root, "link");
            if (Directory.Exists(link))
                Directory.Delete(link);
            Directory.Delete(parent, true);
        }
    }
}
