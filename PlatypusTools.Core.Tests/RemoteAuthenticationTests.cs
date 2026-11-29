using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.UI.Services;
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

    [TestMethod]
    public async Task PairingCodeIsSingleUseEvenForConcurrentExchanges()
    {
        var sessions = new RemoteSessionManager();
        var code = sessions.CreatePairingCode();
        var attempts = await Task.WhenAll(Enumerable.Range(0, 12)
            .Select(_ => Task.Run(() => sessions.ExchangePairingCode(code))));

        var issued = attempts.Single(result => result != null)!;
        Assert.AreEqual(1, attempts.Count(result => result != null));
        Assert.IsNotNull(sessions.Authenticate(issued.Token, false, false));
        Assert.IsNull(sessions.ExchangePairingCode(code));
        sessions.RevokeAll();
    }

    [TestMethod]
    public void PairingCodesAndSessionsExpireAndCanBeRevoked()
    {
        var clock = new TestClock();
        var sessions = new RemoteSessionManager(clock);
        var expiredCode = sessions.CreatePairingCode();
        clock.Advance(RemoteSessionManager.PairingCodeLifetime);
        Assert.IsNull(sessions.ExchangePairingCode(expiredCode));

        var issued = sessions.ExchangePairingCode(sessions.CreatePairingCode())!;
        Assert.IsNotNull(sessions.Authenticate(issued.Token, false, false));
        clock.Advance(RemoteSessionManager.SessionLifetime);
        Assert.IsNull(sessions.Authenticate(issued.Token, false, false));
        Assert.IsTrue(issued.Session.Cancellation.IsCancellationRequested);

        var next = sessions.ExchangePairingCode(sessions.CreatePairingCode())!;
        sessions.RevokeAll();
        Assert.IsNull(sessions.Authenticate(next.Token, false, false));
        Assert.IsTrue(next.Session.Cancellation.IsCancellationRequested);
    }

    [TestMethod]
    public void PairingDoesNotBypassConfiguredIdentityProviders()
    {
        var sessions = new RemoteSessionManager();
        var issued = sessions.ExchangePairingCode(sessions.CreatePairingCode())!;
        Assert.IsNotNull(sessions.Authenticate(issued.Token, false, false));
        Assert.IsNull(sessions.Authenticate(issued.Token, true, false));
        Assert.IsNull(sessions.Authenticate(issued.Token, false, true));

        var entra = sessions.CreateEntraSession(EntraIdAuthResult.Success(
            "user@example.test", claims: new Dictionary<string, string?> { ["tid"] = "t", ["oid"] = "u" },
            expiresAt: DateTimeOffset.UtcNow.AddMinutes(5)))!;
        Assert.IsNotNull(sessions.Authenticate(entra.Token, false, true));
        Assert.IsNull(sessions.Authenticate(entra.Token, true, true));
        Assert.IsNull(sessions.Authenticate(entra.Token, false, false));
        sessions.RevokeAll();
    }

    [TestMethod]
    public void PairingSessionsHaveSeparateVaultIdentities()
    {
        var sessions = new RemoteSessionManager();
        var first = sessions.ExchangePairingCode(sessions.CreatePairingCode())!;
        var second = sessions.ExchangePairingCode(sessions.CreatePairingCode())!;
        var context = new DefaultHttpContext();
        context.Items["AuthProvider"] = "pairing";
        context.Items["PairingIdentity"] = first.Session.Identity;
        Assert.AreEqual(first.Session.Identity, PlatypusRemoteServer.GetVaultIdentity(context));
        Assert.AreNotEqual(first.Session.Identity, second.Session.Identity);
        sessions.RevokeAll();
    }

    [TestMethod]
    public void ExpiredSessionCancellationDoesNotHoldSessionLock()
    {
        var clock = new TestClock();
        var sessions = new RemoteSessionManager(clock);
        var issued = sessions.ExchangePairingCode(sessions.CreatePairingCode())!;
        var callbackCompleted = false;
        using var registration = issued.Session.Cancellation.Register(() =>
        {
            var otherThread = Task.Run(() => sessions.IsIdentityActive(issued.Session.Identity));
            callbackCompleted = otherThread.Wait(TimeSpan.FromSeconds(2));
        });

        clock.Advance(RemoteSessionManager.SessionLifetime);
        Assert.IsNull(sessions.Authenticate(issued.Token, false, false));
        Assert.IsTrue(callbackCompleted);
    }

    [TestMethod]
    public void BrowserOriginCanRequireOriginForCookieAndPairingRequests()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Request.Host = new HostString("remote.example", 47392);
        Assert.IsFalse(PlatypusRemoteServer.IsAllowedBrowserOrigin(context, false));
        Assert.IsTrue(PlatypusRemoteServer.IsAllowedBrowserOrigin(context, true));
        context.Request.Headers.Origin = "https://remote.example:47392";
        Assert.IsTrue(PlatypusRemoteServer.IsAllowedBrowserOrigin(context, false));
        context.Request.Headers.Origin = "https://attacker.example";
        Assert.IsFalse(PlatypusRemoteServer.IsAllowedBrowserOrigin(context, false));
    }

    [TestMethod]
    public async Task NativePairingSendsCodeOnlyInSameOriginHttpsPost()
    {
        var origin = RemoteDesktopAuthentication.CreateOrigin("remote.example", 47392, true);
        using var client = new HttpClient(new StubHttpHandler(async request =>
        {
            Assert.AreEqual(HttpMethod.Post, request.Method);
            Assert.AreEqual("https://remote.example:47392/api/auth/pair", request.RequestUri!.ToString());
            Assert.AreEqual("https://remote.example:47392", request.Headers.GetValues("Origin").Single());
            var body = await request.Content!.ReadAsStringAsync();
            StringAssert.Contains(body, "ABCD1234");
            Assert.IsFalse(request.RequestUri.Query.Contains("ABCD1234"));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }));

        await RemoteDesktopAuthentication.PairAsync(client, origin, "ABCD1234", default);
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            RemoteDesktopAuthentication.PairAsync(client,
                RemoteDesktopAuthentication.CreateOrigin("remote.example", 47392, false), "ABCD1234", default));
    }

    [TestMethod]
    public async Task NativeEntraAuthenticationRejectsUntrustedAuthority()
    {
        var origin = RemoteDesktopAuthentication.CreateOrigin("remote.example", 47392, true);
        using var client = new HttpClient(new StubHttpHandler(request => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(
                "{\"enabled\":true,\"clientId\":\"client\",\"authority\":\"https://attacker.example\",\"scopes\":[\"api://client/access_as_user\"]}",
                Encoding.UTF8, "application/json")
        })));
        await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            RemoteDesktopAuthentication.GetEntraConfigurationAsync(client, origin, default));
    }

    [TestMethod]
    public async Task EntraValidatorRequiresScopeAndMatchingTenantIssuer()
    {
        const string tenant = "11111111-2222-3333-4444-555555555555";
        const string clientId = "test-client";
        var issuer = $"https://login.microsoftonline.com/{tenant}/v2.0";
        using var key = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(key) { KeyId = "test-key" };
        var webKey = JsonWebKeyConverter.ConvertFromRSASecurityKey(signingKey);
        webKey.AdditionalData["issuer"] = "https://login.microsoftonline.com/{tenantid}/v2.0";
        var config = new OpenIdConnectConfiguration
        {
            Issuer = "https://login.microsoftonline.com/{tenantid}/v2.0",
            JsonWebKeySet = new JsonWebKeySet()
        };
        config.JsonWebKeySet.Keys.Add(webKey);
        config.SigningKeys.Add(webKey);
        var manager = new ConfigurationManager<OpenIdConnectConfiguration>(
            "https://example.test/metadata", new StaticOidcRetriever(config));
        var validator = new EntraIdTokenValidator(true, clientId, "common", clientId, manager);
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256);

        string Token(string tokenIssuer, string? scope, string tokenTenant = tenant)
            => CreateEntraToken(tokenIssuer, clientId, tokenTenant, scope, credentials);

        Assert.IsFalse((await validator.ValidateTokenAsync(Token(issuer, null))).IsAuthenticated);
        Assert.IsFalse((await validator.ValidateTokenAsync(Token(issuer, "unrelated"))).IsAuthenticated);
        Assert.IsFalse((await validator.ValidateTokenAsync(Token(issuer, "access_as_user_extra"))).IsAuthenticated);
        Assert.IsFalse((await validator.ValidateTokenAsync(Token("https://attacker.example", "access_as_user"))).IsAuthenticated);
        Assert.IsFalse((await validator.ValidateTokenAsync(Token(issuer, "access_as_user", "not-a-tenant"))).IsAuthenticated);
        var valid = await validator.ValidateTokenAsync(Token(issuer, "other access_as_user"));
        Assert.IsTrue(valid.IsAuthenticated, valid.ErrorMessage);
        var v1 = await validator.ValidateTokenAsync(Token($"https://sts.windows.net/{tenant}/", "access_as_user"));
        Assert.IsTrue(v1.IsAuthenticated, v1.ErrorMessage);

        webKey.AdditionalData["issuer"] = "https://login.microsoftonline.com/aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee/v2.0";
        Assert.IsFalse((await validator.ValidateTokenAsync(Token(issuer, "access_as_user"))).IsAuthenticated);
        webKey.AdditionalData.Remove("issuer");
        Assert.IsFalse((await validator.ValidateTokenAsync(Token(issuer, "access_as_user"))).IsAuthenticated);

        webKey.AdditionalData["issuer"] = "https://login.microsoftonline.com/{tenantid}/v2.0";
        const string personalTenant = "9188040d-6c67-4c5b-b112-36a304b66dad";
        var personalIssuer = $"https://login.microsoftonline.com/{personalTenant}/v2.0";
        var organizations = new EntraIdTokenValidator(true, clientId, "organizations", clientId, manager);
        Assert.IsFalse((await organizations.ValidateTokenAsync(Token(personalIssuer, "access_as_user", personalTenant))).IsAuthenticated);
        var personal = await validator.ValidateTokenAsync(Token(personalIssuer, "access_as_user", personalTenant));
        Assert.IsTrue(personal.IsAuthenticated, personal.ErrorMessage);

        config.Issuer = issuer;
        var singleTenant = new EntraIdTokenValidator(true, clientId, "example.test", clientId, manager);
        var singleValid = await singleTenant.ValidateTokenAsync(Token(issuer, "access_as_user"));
        Assert.IsTrue(singleValid.IsAuthenticated, singleValid.ErrorMessage);
        Assert.IsFalse((await singleTenant.ValidateTokenAsync(Token(personalIssuer, "access_as_user", personalTenant))).IsAuthenticated);
    }

    [TestMethod]
    public async Task RealServerRequiresPairingAndRejectsCrossOriginRequests()
    {
        await using var fixture = await TestRemoteServer.StartAsync(new EntraConfig());
        var client = fixture.Client;
        var origin = client.BaseAddress!.GetLeftPart(UriPartial.Authority);

        Assert.AreEqual(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/playback/now-playing")).StatusCode);
        var code = fixture.Server.GeneratePairingCode();

        using (var blocked = PairingRequest(code, "https://attacker.example"))
            Assert.AreEqual(HttpStatusCode.Forbidden, (await client.SendAsync(blocked)).StatusCode);

        using var pair = PairingRequest(code, origin);
        using var paired = await client.SendAsync(pair);
        Assert.AreEqual(HttpStatusCode.OK, paired.StatusCode);
        var cookie = paired.Headers.GetValues("Set-Cookie").Single();
        StringAssert.Contains(cookie, RemoteSessionManager.CookieName + "=");
        StringAssert.Contains(cookie, "secure");
        StringAssert.Contains(cookie, "httponly");
        StringAssert.Contains(cookie, "samesite=strict");
        StringAssert.Contains(cookie, "path=/");

        using (var replay = PairingRequest(code, origin))
            Assert.AreEqual(HttpStatusCode.Unauthorized, (await client.SendAsync(replay)).StatusCode);
        Assert.AreEqual(HttpStatusCode.OK, (await client.GetAsync("/api/playback/now-playing")).StatusCode);

        using (var play = new HttpRequestMessage(HttpMethod.Post, "/api/playback/play"))
        {
            play.Headers.Add("Origin", "https://attacker.example");
            Assert.AreEqual(HttpStatusCode.Forbidden, (await client.SendAsync(play)).StatusCode);
        }
        Assert.AreEqual(0, fixture.Audio.PlayCount);
        using (var play = new HttpRequestMessage(HttpMethod.Post, "/api/playback/play"))
            Assert.AreEqual(HttpStatusCode.Forbidden, (await client.SendAsync(play)).StatusCode);
        using (var play = new HttpRequestMessage(HttpMethod.Post, "/api/playback/play"))
        {
            play.Headers.Add("Origin", origin);
            Assert.AreEqual(HttpStatusCode.NoContent, (await client.SendAsync(play)).StatusCode);
        }
        Assert.AreEqual(1, fixture.Audio.PlayCount);

        using (var socket = new HttpRequestMessage(HttpMethod.Get, "/ws/remote-desktop"))
        {
            socket.Headers.Connection.Add("Upgrade");
            socket.Headers.Upgrade.ParseAdd("websocket");
            socket.Headers.Add("Sec-WebSocket-Version", "13");
            socket.Headers.Add("Sec-WebSocket-Key", Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)));
            socket.Headers.Add("Origin", "https://attacker.example");
            Assert.AreEqual(HttpStatusCode.Forbidden, (await client.SendAsync(socket)).StatusCode);
        }

        await fixture.Server.RevokeRemoteSessionsAsync();
        Assert.AreEqual(HttpStatusCode.Unauthorized,
            (await client.GetAsync("/api/playback/now-playing")).StatusCode);
    }

    [TestMethod]
    public async Task EntraSignInAssetsAreServedBeforeAuthentication()
    {
        await using var fixture = await TestRemoteServer.StartAsync(
            new EntraConfig { EntraIdAuthEnabled = true, ClientId = "test-client", TenantId = "common" });
        foreach (var path in new[] { "/authentication/redirect.html", "/msal-browser.min.js", "/msal-redirect-bridge.min.js" })
        {
            using var response = await fixture.Client.GetAsync(path);
            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, path);
            Assert.IsFalse(string.IsNullOrWhiteSpace(await response.Content.ReadAsStringAsync()), path);
        }
    }

    [TestMethod]
    public async Task EntraTokenExchangeCreatesAndRevokesAuthenticatedSession()
    {
        const string tenant = "11111111-2222-3333-4444-555555555555";
        const string clientId = "test-client";
        var issuer = $"https://login.microsoftonline.com/{tenant}/v2.0";
        using var key = RSA.Create(2048);
        var signingKey = new RsaSecurityKey(key) { KeyId = "test-key" };
        var webKey = JsonWebKeyConverter.ConvertFromRSASecurityKey(signingKey);
        webKey.AdditionalData["issuer"] = "https://login.microsoftonline.com/{tenantid}/v2.0";
        var config = new OpenIdConnectConfiguration
        {
            Issuer = "https://login.microsoftonline.com/{tenantid}/v2.0",
            JsonWebKeySet = new JsonWebKeySet()
        };
        config.JsonWebKeySet.Keys.Add(webKey);
        config.SigningKeys.Add(webKey);
        var manager = new ConfigurationManager<OpenIdConnectConfiguration>(
            "https://example.test/metadata", new StaticOidcRetriever(config));
        var validator = new EntraIdTokenValidator(true, clientId, "common", clientId, manager);
        var credentials = new SigningCredentials(signingKey, SecurityAlgorithms.RsaSha256);
        await using var fixture = await TestRemoteServer.StartAsync(
            new EntraConfig { EntraIdAuthEnabled = true, ClientId = clientId, TenantId = "common" }, validator);
        var origin = fixture.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);

        async Task<HttpResponseMessage> ExchangeAsync(string? scope, string requestOrigin)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/entra-session");
            request.Headers.Add("Origin", requestOrigin);
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer", CreateEntraToken(issuer, clientId, tenant, scope, credentials));
            return await fixture.Client.SendAsync(request);
        }

        using (var blocked = await ExchangeAsync("access_as_user", "https://attacker.example"))
            Assert.AreEqual(HttpStatusCode.Forbidden, blocked.StatusCode);
        using (var unscoped = await ExchangeAsync(null, origin))
            Assert.AreEqual(HttpStatusCode.Unauthorized, unscoped.StatusCode);
        using (var exchange = await ExchangeAsync("access_as_user", origin))
        {
            Assert.AreEqual(HttpStatusCode.OK, exchange.StatusCode);
            var cookie = exchange.Headers.GetValues("Set-Cookie").Single();
            StringAssert.Contains(cookie, RemoteSessionManager.CookieName + "=");
            StringAssert.Contains(cookie, "secure");
            StringAssert.Contains(cookie, "httponly");
            StringAssert.Contains(cookie, "samesite=strict");
        }
        Assert.AreEqual(HttpStatusCode.OK, (await fixture.Client.GetAsync("/api/playback/now-playing")).StatusCode);
        await fixture.Server.RevokeRemoteSessionsAsync();
        Assert.AreEqual(HttpStatusCode.Unauthorized, (await fixture.Client.GetAsync("/api/playback/now-playing")).StatusCode);
    }

    [TestMethod]
    public async Task RevokingPairingTerminatesAnOpenRemoteDesktopConnection()
    {
        await using var fixture = await TestRemoteServer.StartAsync(new EntraConfig());
        var origin = fixture.Client.BaseAddress!.GetLeftPart(UriPartial.Authority);
        using var request = PairingRequest(fixture.Server.GeneratePairingCode(), origin);
        using var response = await fixture.Client.SendAsync(request);
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);

        var cookie = response.Headers.GetValues("Set-Cookie").Single().Split(';')[0];
        using var socket = fixture.CreateWebSocket(cookie, origin);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var socketUri = new UriBuilder(fixture.Client.BaseAddress) { Scheme = "wss", Path = "/ws/remote-desktop" }.Uri;
        await socket.ConnectAsync(socketUri, timeout.Token);

        var bytes = Encoding.UTF8.GetBytes("connected");
        await socket.SendAsync(bytes, WebSocketMessageType.Text, true, timeout.Token);
        var buffer = new byte[32];
        var echoed = await socket.ReceiveAsync(buffer, timeout.Token);
        Assert.AreEqual("connected", Encoding.UTF8.GetString(buffer, 0, echoed.Count));

        await fixture.Server.RevokeRemoteSessionsAsync();
        await fixture.SocketRevoked.Task.WaitAsync(timeout.Token);
        try
        {
            var closed = await socket.ReceiveAsync(buffer, timeout.Token);
            Assert.AreEqual(WebSocketMessageType.Close, closed.MessageType);
        }
        catch (WebSocketException)
        {
            // An aborted transport also confirms that the connection was terminated.
        }
    }

    [DataTestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task RealServerDoesNotAllowPairingWhenIdentityProviderIsConfigured(bool cloudflare)
    {
        var config = cloudflare
            ? new EntraConfig { CloudflareZeroTrustEnabled = true, CloudflareTeamDomain = "test", CloudflareAudience = "test" }
            : new EntraConfig { EntraIdAuthEnabled = true, ClientId = "test-client", TenantId = "test-tenant" };
        await using var fixture = await TestRemoteServer.StartAsync(config);
        Assert.ThrowsException<InvalidOperationException>(() => fixture.Server.GeneratePairingCode());
        using var request = PairingRequest("00000000-00000000-00000000-00000000",
            fixture.Client.BaseAddress!.GetLeftPart(UriPartial.Authority));
        Assert.AreEqual(HttpStatusCode.Forbidden, (await fixture.Client.SendAsync(request)).StatusCode);
        Assert.AreEqual(HttpStatusCode.Unauthorized,
            (await fixture.Client.GetAsync("/api/playback/now-playing")).StatusCode);
    }

    private static HttpRequestMessage PairingRequest(string code, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/pair");
        request.Headers.Add("Origin", origin);
        request.Content = new StringContent(JsonSerializer.Serialize(new { code }), Encoding.UTF8, "application/json");
        return request;
    }

    private static string CreateEntraToken(
        string issuer, string audience, string tenant, string? scope, SigningCredentials credentials)
    {
        var claims = new List<Claim>
        {
            new("tid", tenant),
            new("oid", "user"),
            new("preferred_username", "user@example.test")
        };
        if (scope != null) claims.Add(new Claim("scp", scope));
        var jwt = new JwtSecurityToken(issuer, audience, claims,
            DateTime.UtcNow.AddMinutes(-1), DateTime.UtcNow.AddMinutes(5), credentials);
        return new JwtSecurityTokenHandler().WriteToken(jwt);
    }

    private sealed class TestRemoteServer : IAsyncDisposable
    {
        private readonly RSA _key = RSA.Create(2048);
        private readonly X509Certificate2 _certificate;
        internal PlatypusRemoteServer Server { get; }
        internal HttpClient Client { get; }
        internal TestAudioBridge Audio { get; } = new();
        internal TaskCompletionSource SocketRevoked { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        private TestRemoteServer(EntraConfig config, EntraIdTokenValidator? validator)
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();

            var request = new CertificateRequest("CN=localhost", _key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            request.CertificateExtensions.Add(new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") }, false));
            var names = new SubjectAlternativeNameBuilder();
            names.AddIpAddress(IPAddress.Loopback);
            request.CertificateExtensions.Add(names.Build());
            using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddHours(1));
            _certificate = X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx), null);
            Server = new PlatypusRemoteServer(port, config, _certificate, Audio, HandleTestSocketAsync, validator);
            Client = new HttpClient(new HttpClientHandler
            {
                AllowAutoRedirect = false,
                UseProxy = false,
                CookieContainer = new CookieContainer(),
                ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                    certificate?.Thumbprint == _certificate.Thumbprint
            }) { BaseAddress = new Uri($"https://127.0.0.1:{port}"), Timeout = TimeSpan.FromSeconds(10) };
        }

        internal ClientWebSocket CreateWebSocket(string cookie, string origin)
        {
            var socket = new ClientWebSocket();
            socket.Options.SetRequestHeader("Origin", origin);
            socket.Options.Cookies = new CookieContainer();
            socket.Options.Cookies.SetCookies(Client.BaseAddress!, cookie);
            socket.Options.RemoteCertificateValidationCallback = (_, certificate, _, _) =>
                certificate?.GetCertHashString() == _certificate.Thumbprint;
            return socket;
        }

        private async Task HandleTestSocketAsync(WebSocket socket, CancellationToken cancellation)
        {
            try
            {
                var buffer = new byte[32];
                var received = await socket.ReceiveAsync(buffer, cancellation);
                await socket.SendAsync(buffer.AsMemory(0, received.Count), received.MessageType, true, cancellation);
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellation);
            }
            catch (OperationCanceledException)
            {
                SocketRevoked.TrySetResult();
                socket.Abort();
            }
        }

        internal static async Task<TestRemoteServer> StartAsync(EntraConfig config, EntraIdTokenValidator? validator = null)
        {
            var fixture = new TestRemoteServer(config, validator);
            try
            {
                await fixture.Server.StartAsync();
                return fixture;
            }
            catch
            {
                await fixture.DisposeAsync();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Server.StopAsync();
            Server.Dispose();
            _certificate.Dispose();
            _key.Dispose();
        }
    }

    private sealed class TestAudioBridge : IAudioServiceBridge
    {
        internal int PlayCount { get; private set; }
        public Task<NowPlayingDto> GetNowPlayingAsync() => Task.FromResult(new NowPlayingDto());
        public Task<IEnumerable<QueueItemDto>> GetQueueAsync() => Task.FromResult<IEnumerable<QueueItemDto>>(Array.Empty<QueueItemDto>());
        public Task PlayAsync() { PlayCount++; return Task.CompletedTask; }
        public Task PauseAsync() => Task.CompletedTask;
        public Task PlayPauseAsync() => Task.CompletedTask;
        public Task StopAsync() => Task.CompletedTask;
        public Task NextAsync() => Task.CompletedTask;
        public Task PreviousAsync() => Task.CompletedTask;
        public Task SeekAsync(TimeSpan position) => Task.CompletedTask;
        public Task SetVolumeAsync(double volume) => Task.CompletedTask;
        public Task PlayQueueItemAsync(int index) => Task.CompletedTask;
        public Task ToggleShuffleAsync() => Task.CompletedTask;
        public Task ToggleRepeatAsync() => Task.CompletedTask;
        public Task<IEnumerable<LibraryItemDto>> GetLibraryAsync() => Task.FromResult<IEnumerable<LibraryItemDto>>(Array.Empty<LibraryItemDto>());
        public Task<IEnumerable<LibraryItemDto>> SearchLibraryAsync(string query) => GetLibraryAsync();
        public Task PlayFileAsync(string filePath) => Task.CompletedTask;
        public Task AddToQueueAsync(string filePath) => Task.CompletedTask;
        public event EventHandler<NowPlayingDto>? PlaybackStateChanged { add { } remove { } }
        public event EventHandler<TimeSpan>? PositionChanged { add { } remove { } }
        public event EventHandler<IEnumerable<QueueItemDto>>? QueueChanged { add { } remove { } }
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, System.Threading.CancellationToken cancellationToken) => send(request);
    }

    private sealed class StaticOidcRetriever(OpenIdConnectConfiguration config)
        : IConfigurationRetriever<OpenIdConnectConfiguration>
    {
        public Task<OpenIdConnectConfiguration> GetConfigurationAsync(string address, IDocumentRetriever retriever,
            System.Threading.CancellationToken cancellationToken) => Task.FromResult(config);
    }

    private sealed class TestClock : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan duration) => _now += duration;
    }
}
