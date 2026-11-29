using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Core.Services;
using PlatypusTools.UI.Services;

namespace PlatypusTools.Core.Tests;

[TestClass]
public sealed class SecureBrowserTests
{
    [DataTestMethod]
    [DataRow("http://localhost")]
    [DataRow("https://127.0.0.1")]
    [DataRow("https://10.0.0.1")]
    [DataRow("https://user:password@example.com")]
    [DataRow("https://example.com:445")]
    public void BookmarksRejectLocalAndUnsafeDestinations(string url)
    {
        Assert.ThrowsException<ArgumentException>(() => SecureBrowserService.ValidatePublicHttpUrl(url));
    }

    [TestMethod]
    public void BookmarksAllowPublicWebDestinations()
    {
        Assert.AreEqual("https://example.com/", SecureBrowserService.ValidatePublicHttpUrl("https://example.com"));
    }

    [TestMethod]
    public void VpnProfilesRejectHooksAndPrivateEndpoints()
    {
        var path = Path.Combine(Path.GetTempPath(), $"platypus-vpn-test-{Guid.NewGuid():N}.conf");
        try
        {
            const string template = "[Interface]\nPrivateKey=test\n[Peer]\nPublicKey=test\n";
            File.WriteAllText(path, template + "Endpoint=8.8.8.8:51820\n");
            SecureBrowserService.ValidateVpnConfiguration(path);
            File.WriteAllText(path, template + "Endpoint=192.168.1.1:51820\n");
            Assert.ThrowsException<ArgumentException>(() => SecureBrowserService.ValidateVpnConfiguration(path));
            File.WriteAllText(path, template + "Endpoint=8.8.8.8:51820\nPostUp=echo unsafe\n");
            Assert.ThrowsException<ArgumentException>(() => SecureBrowserService.ValidateVpnConfiguration(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [DataTestMethod]
    [DataRow("8.8.8.8", true)]
    [DataRow("192.0.0.9", true)]
    [DataRow("192.0.0.8", false)]
    [DataRow("100.64.0.1", false)]
    [DataRow("198.18.0.1", false)]
    [DataRow("203.0.113.1", false)]
    [DataRow("2001:4860:4860::8888", true)]
    [DataRow("2001:db8::1", false)]
    [DataRow("3fff::1", false)]
    [DataRow("::ffff:8.8.8.8", false)]
    public void PublicAddressClassificationExcludesSpecialRanges(string address, bool expected)
    {
        Assert.AreEqual(expected, PublicIpAddress.IsPublic(IPAddress.Parse(address)));
    }

    [TestMethod]
    public async Task ShutdownCancelsStartupAndRemovesPartialSession()
    {
        var root = Path.Combine(Path.GetTempPath(), $"platypus-browser-test-{Guid.NewGuid():N}");
        var startupReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commands = new List<string>();
        async Task<string> Run(string executable, IReadOnlyList<string> arguments, CancellationToken token, TimeSpan? timeout)
        {
            if (arguments.Contains("up"))
            {
                startupReached.SetResult();
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            }
            if (arguments.Contains("down"))
                commands.Add("down");
            return arguments.Contains("info") ? "linux" : "28.0.0";
        }

        try
        {
            using var service = new SecureBrowserService(root, root, Run, "docker.exe");
            var start = service.StartAsync("ordinary", null);
            var first = await Task.WhenAny(startupReached.Task, start).WaitAsync(TimeSpan.FromSeconds(10));
            if (first == start)
                await start;

            var shutdown = service.ShutdownAsync();
            try
            {
                await start;
                Assert.Fail("Startup should have been canceled.");
            }
            catch (OperationCanceledException)
            {
            }
            await shutdown;

            Assert.IsFalse(service.HasSession);
            Assert.AreEqual(1, commands.Count(command => command == "down"));
            try
            {
                await service.StartAsync("ordinary", null);
                Assert.Fail("Startup should be refused during shutdown.");
            }
            catch (OperationCanceledException)
            {
            }
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, true);
        }
    }
}
