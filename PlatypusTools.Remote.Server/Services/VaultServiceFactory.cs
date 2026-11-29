using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Security.Claims;
using System.Text.Json;

namespace PlatypusTools.Remote.Server.Services;

public interface IVaultServiceFactory
{
    IVaultService? ForPrincipal(ClaimsPrincipal? principal);
    IVaultService ForLocalToken();
}

public sealed class VaultServiceFactory : IVaultServiceFactory, IDisposable
{
    private const string LocalTokenIdentity = "local-token-vault";
    private readonly ConcurrentDictionary<string, Lazy<VaultService>> _vaults = new(StringComparer.Ordinal);
    private readonly ILoggerFactory _loggerFactory;

    public VaultServiceFactory(ILoggerFactory loggerFactory)
    {
        _loggerFactory = loggerFactory;
    }

    public IVaultService? ForPrincipal(ClaimsPrincipal? principal)
    {
        var issuer = FindClaim(principal, "iss", "http://schemas.microsoft.com/identity/claims/issuer");
        var tenant = FindClaim(principal, "tid", "http://schemas.microsoft.com/identity/claims/tenantid");
        var user = FindClaim(principal, "oid", "http://schemas.microsoft.com/identity/claims/objectidentifier");
        var userClaim = "oid";
        if (string.IsNullOrWhiteSpace(user))
        {
            user = FindClaim(principal, "sub", ClaimTypes.NameIdentifier);
            userClaim = "sub";
        }

        if (string.IsNullOrWhiteSpace(issuer) ||
            string.IsNullOrWhiteSpace(tenant) ||
            string.IsNullOrWhiteSpace(user))
        {
            return null;
        }

        var identity = JsonSerializer.SerializeToUtf8Bytes(new[] { issuer, tenant, userClaim, user });
        var key = $"entra:{Convert.ToHexString(SHA256.HashData(identity))}";
        return GetOrCreate(key);
    }

    public IVaultService ForLocalToken() => GetOrCreate(LocalTokenIdentity);

    private IVaultService GetOrCreate(string key) =>
        _vaults.GetOrAdd(
            key,
            _ => new Lazy<VaultService>(CreateVault, LazyThreadSafetyMode.ExecutionAndPublication)).Value;

    private VaultService CreateVault() =>
        new(_loggerFactory.CreateLogger<VaultService>());

    private static string? FindClaim(ClaimsPrincipal? principal, params string[] claimTypes)
    {
        foreach (var claimType in claimTypes)
        {
            var value = principal?.FindFirst(claimType)?.Value;
            if (!string.IsNullOrWhiteSpace(value))
                return value;
        }

        return null;
    }

    public void Dispose()
    {
        foreach (var vault in _vaults.Values)
        {
            if (vault.IsValueCreated)
                vault.Value.Dispose();
        }
        _vaults.Clear();
    }
}
