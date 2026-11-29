using System.Security.Cryptography;
using System.Text;

namespace PlatypusTools.UI.Services.RemoteServer;

internal sealed class RemoteSessionManager
{
    internal const string CookieName = "__Host-platypus-remote";
    internal static readonly TimeSpan PairingCodeLifetime = TimeSpan.FromMinutes(2);
    internal static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(8);
    private const int MaxSessions = 128;

    private readonly object _sync = new();
    private readonly Dictionary<string, RemoteSession> _sessions = new();
    private readonly TimeProvider _clock;
    private byte[]? _pairingCodeHash;
    private DateTimeOffset _pairingCodeExpiresAt;

    internal RemoteSessionManager(TimeProvider? clock = null)
    {
        _clock = clock ?? TimeProvider.System;
    }

    internal string CreatePairingCode()
    {
        var bytes = RandomNumberGenerator.GetBytes(16);
        var code = Convert.ToHexString(bytes);
        lock (_sync)
        {
            _pairingCodeHash = SHA256.HashData(bytes);
            _pairingCodeExpiresAt = _clock.GetUtcNow() + PairingCodeLifetime;
        }

        return $"{code[..8]}-{code[8..16]}-{code[16..24]}-{code[24..]}";
    }

    internal IssuedRemoteSession? ExchangePairingCode(string? code)
    {
        var normalized = code?.Replace("-", "", StringComparison.Ordinal)
            .Replace(" ", "", StringComparison.Ordinal).Trim();
        if (normalized?.Length != 32 || !normalized.All(Uri.IsHexDigit))
            return null;

        var hash = SHA256.HashData(Convert.FromHexString(normalized));
        RemoveExpiredSessions();
        lock (_sync)
        {
            var now = _clock.GetUtcNow();
            if (_pairingCodeHash == null || now >= _pairingCodeExpiresAt
                || !CryptographicOperations.FixedTimeEquals(hash, _pairingCodeHash))
                return null;

            var issued = IssueSession("pairing", null, null, now + SessionLifetime, now);
            _pairingCodeHash = null;
            return issued;
        }
    }

    internal IssuedRemoteSession? CreateEntraSession(EntraIdAuthResult result)
    {
        RemoveExpiredSessions();
        lock (_sync)
        {
            var now = _clock.GetUtcNow();
            if (!result.IsAuthenticated || result.ExpiresAt == null || result.ExpiresAt <= now)
                return null;
            var maximumExpiry = now + SessionLifetime;
            var expiresAt = result.ExpiresAt.Value < maximumExpiry ? result.ExpiresAt.Value : maximumExpiry;
            return IssueSession("entra-id", result.Email, result.Claims, expiresAt, now);
        }
    }

    private IssuedRemoteSession IssueSession(
        string provider, string? email, IDictionary<string, string?>? claims, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        if (_sessions.Count >= MaxSessions)
            throw new InvalidOperationException("The remote session limit has been reached. Revoke existing sessions and try again.");

        var token = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var session = new RemoteSession(provider, email, claims, expiresAt, now);
        _sessions.Add(HashToken(token), session);
        return new IssuedRemoteSession(token, session);
    }

    internal RemoteSession? Authenticate(string? token, bool cloudflareConfigured, bool entraConfigured)
    {
        if (token?.Length != 43 || !token.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_'))
            return null;

        RemoveExpiredSessions();
        RemoteSession? expired = null;
        RemoteSession? authenticated = null;
        lock (_sync)
        {
            var hash = HashToken(token);
            if (_sessions.TryGetValue(hash, out var session))
            {
                if (session.ExpiresAt <= _clock.GetUtcNow())
                {
                    _sessions.Remove(hash);
                    expired = session;
                }
                else if (!cloudflareConfigured
                    && (entraConfigured ? session.Provider == "entra-id" : session.Provider == "pairing"))
                {
                    authenticated = session;
                }
            }
        }
        expired?.Revoke();
        return authenticated;
    }

    internal bool IsIdentityActive(string identity)
    {
        RemoveExpiredSessions();
        lock (_sync)
        {
            return _sessions.Values.Any(session =>
                session.Identity == identity && session.ExpiresAt > _clock.GetUtcNow());
        }
    }

    internal void Revoke(string? token)
    {
        if (string.IsNullOrEmpty(token))
            return;

        RemoteSession? session;
        lock (_sync)
        {
            _sessions.Remove(HashToken(token), out session);
        }
        session?.Revoke();
    }

    internal void RevokeAll()
    {
        RemoteSession[] sessions;
        lock (_sync)
        {
            _pairingCodeHash = null;
            sessions = _sessions.Values.ToArray();
            _sessions.Clear();
        }

        foreach (var session in sessions)
            session.Revoke();
    }

    private void RemoveExpiredSessions()
    {
        RemoteSession[] expired;
        lock (_sync)
        {
            var now = _clock.GetUtcNow();
            var keys = _sessions.Where(item => item.Value.ExpiresAt <= now).Select(item => item.Key).ToArray();
            expired = keys.Select(key => _sessions[key]).ToArray();
            foreach (var key in keys)
                _sessions.Remove(key);
        }
        foreach (var session in expired)
            session.Revoke();
    }

    private static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
}

internal sealed class RemoteSession
{
    private readonly CancellationTokenSource _revoked = new();

    internal RemoteSession(
        string provider, string? email, IDictionary<string, string?>? claims, DateTimeOffset expiresAt, DateTimeOffset now)
    {
        Provider = provider;
        Email = email;
        Claims = claims == null ? null : new Dictionary<string, string?>(claims);
        ExpiresAt = expiresAt;
        Identity = $"pairing:{Guid.NewGuid():N}";
        Cancellation = _revoked.Token;
        _revoked.CancelAfter(expiresAt - now);
    }

    internal string Provider { get; }
    internal string? Email { get; }
    internal Dictionary<string, string?>? Claims { get; }
    internal DateTimeOffset ExpiresAt { get; }
    internal string Identity { get; }
    internal CancellationToken Cancellation { get; }

    internal void Revoke()
    {
        _revoked.Cancel();
        _revoked.Dispose();
    }
}

internal sealed record IssuedRemoteSession(string Token, RemoteSession Session);
