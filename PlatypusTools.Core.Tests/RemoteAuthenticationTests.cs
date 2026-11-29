using System.Collections.Generic;
using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.UI.Services.RemoteServer;

namespace PlatypusTools.Core.Tests;

[TestClass]
public class RemoteAuthenticationTests
{
    [TestMethod]
    public void ApiAndHubPathsAreNotPublicStaticAssets()
    {
        Assert.IsTrue(PlatypusRemoteServer.IsPublicStaticAsset("/app.js"));
        Assert.IsFalse(PlatypusRemoteServer.IsPublicStaticAsset("/api/vault/items/secrets.js"));
        Assert.IsFalse(PlatypusRemoteServer.IsPublicStaticAsset("/API/vault/items/secrets.png"));
        Assert.IsFalse(PlatypusRemoteServer.IsPublicStaticAsset("/hub/platypus/client.js"));
    }

    [TestMethod]
    public void VaultIdentityRequiresTenantAndStableEntraSubject()
    {
        var context = new DefaultHttpContext();
        context.Items["AuthProvider"] = "entra-id";
        context.Items["CfClaims"] = new Dictionary<string, string?>
        {
            ["tid"] = "tenant-1",
            ["oid"] = "user-1"
        };
        Assert.AreEqual("entra:tenant-1:user-1", PlatypusRemoteServer.GetVaultIdentity(context));

        context.Items["CfClaims"] = new Dictionary<string, string?> { ["oid"] = "user-1" };
        Assert.IsNull(PlatypusRemoteServer.GetVaultIdentity(context));
    }

    [TestMethod]
    public void VaultIdentitySeparatesAuthenticationProviders()
    {
        var context = new DefaultHttpContext();
        context.Items["AuthProvider"] = "cloudflare-zero-trust";
        context.Items["CfClaims"] = new Dictionary<string, string?> { ["sub"] = "user-1" };
        Assert.AreEqual("cloudflare:user-1", PlatypusRemoteServer.GetVaultIdentity(context));
        context.Items["CfClaims"] = new Dictionary<string, string?>();
        Assert.IsNull(PlatypusRemoteServer.GetVaultIdentity(context));
    }

    [DataTestMethod]
    [DataRow("https://remote.example", true)]
    [DataRow("https://REMOTE.EXAMPLE:443", true)]
    [DataRow("https://attacker.example", false)]
    [DataRow("http://remote.example", false)]
    [DataRow("https://remote.example:444", false)]
    [DataRow("https://remote.example.attacker.example", false)]
    [DataRow("null", false)]
    [DataRow("https://remote.example/path", false)]
    public void WebSocketOriginMustMatchRequestAuthority(string origin, bool allowed)
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("remote.example");
        context.Request.Headers.Origin = origin;

        Assert.AreEqual(allowed, PlatypusRemoteServer.IsAllowedWebSocketOrigin(context));
    }

    [TestMethod]
    public void WebSocketAllowsNativeClientsWithoutOriginButRejectsMultipleOrigins()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("remote.example");
        Assert.IsTrue(PlatypusRemoteServer.IsAllowedWebSocketOrigin(context));
        context.Request.Headers.Origin = new[] { "https://remote.example", "https://attacker.example" };
        Assert.IsFalse(PlatypusRemoteServer.IsAllowedWebSocketOrigin(context));
    }
}
