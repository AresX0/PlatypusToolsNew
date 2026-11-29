using System.Security.Claims;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Remote.Server.Services;

namespace PlatypusTools.Remote.Server.Tests;

[TestClass]
public sealed class VaultServiceFactoryTests
{
    [TestMethod]
    public void ReusesVaultOnlyForSameIssuerTenantAndUser()
    {
        using var factory = new VaultServiceFactory(NullLoggerFactory.Instance);

        var first = factory.ForPrincipal(CreatePrincipal("issuer-a", "tenant-a", "user-a"));
        var sameIdentity = factory.ForPrincipal(CreatePrincipal("issuer-a", "tenant-a", "user-a"));
        var otherIssuer = factory.ForPrincipal(CreatePrincipal("issuer-b", "tenant-a", "user-a"));
        var otherTenant = factory.ForPrincipal(CreatePrincipal("issuer-a", "tenant-b", "user-a"));
        var otherUser = factory.ForPrincipal(CreatePrincipal("issuer-a", "tenant-a", "user-b"));
        var localToken = factory.ForLocalToken();

        Assert.IsNotNull(first);
        Assert.AreSame(first, sameIdentity);
        Assert.AreNotSame(first, otherIssuer);
        Assert.AreNotSame(first, otherTenant);
        Assert.AreNotSame(first, otherUser);
        Assert.AreNotSame(first, localToken);
    }

    [TestMethod]
    public void RejectsPrincipalWithoutStableIdentityClaims()
    {
        using var factory = new VaultServiceFactory(NullLoggerFactory.Instance);
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [new Claim("sub", "user-a")],
            authenticationType: "Bearer"));

        Assert.IsNull(factory.ForPrincipal(principal));
    }

    private static ClaimsPrincipal CreatePrincipal(string issuer, string tenant, string user) =>
        new(new ClaimsIdentity(
        [
            new Claim("iss", issuer),
            new Claim("tid", tenant),
            new Claim("oid", user)
        ],
        authenticationType: "Bearer"));
}
