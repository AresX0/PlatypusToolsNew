using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Core.Services.AgentDefense;

namespace PlatypusTools.Core.Tests;

[TestClass]
public sealed class AgentDefenseTests
{
    [TestMethod]
    public void PublicRecommendationsLinkToTrustedPublicSources()
    {
        Assert.IsTrue(AgentDefenseCatalog.PublicRecommendations.Count > 0);
        Assert.IsTrue(AgentDefenseCatalog.PublicRecommendations.All(link =>
            AgentDefenseCatalog.IsTrustedLink(link.Url)));
    }

    [TestMethod]
    public void ScannerDoesNotExposeAdjacentSecrets()
    {
        var first = "sample-secret-value-123456";
        var second = "another-sensitive-value";
        var findings = ExposureScanner.ScanText($"client_secret=\"{first}\" password=\"{second}\"");
        Assert.IsTrue(findings.Count > 0);
        Assert.IsTrue(findings.All(f => !f.RedactedPreview.Contains(first) && !f.RedactedPreview.Contains(second)));
    }

    [TestMethod]
    public void ScannerDetectsSecretsInUnicodeFilesAndSkipsBinaryContent()
    {
        var root = Path.Combine(Path.GetTempPath(), $"platypus-scan-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        const string secret = "sample-secret-value-123456";
        try
        {
            Encoding[] encodings =
            [
                Encoding.Unicode,
                Encoding.BigEndianUnicode,
                new UTF32Encoding(false, true),
                new UTF32Encoding(true, true)
            ];
            for (var index = 0; index < encodings.Length; index++)
                File.WriteAllText(Path.Combine(root, $"{index}.txt"), $"client_secret=\"{secret}\"", encodings[index]);
            File.WriteAllBytes(Path.Combine(root, "binary.txt"), [0, 1, 2, 0, 3]);

            var result = ExposureScanner.Scan(root);

            Assert.AreEqual(4, result.Findings.Count);
            Assert.AreEqual(1, result.FilesSkipped);
            Assert.IsTrue(result.Findings.All(finding => !finding.RedactedPreview.Contains(secret)));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [TestMethod]
    public void TrafficEvidenceOmitsQueriesAndRedactsConfiguredCanaries()
    {
        const string canary = "sample-canary-token";
        var record = new AgentTrafficRecord(DateTimeOffset.UtcNow, "203.0.113.1", "GET",
            "/path/" + canary, "password=not-for-export", 200, "test", null);
        var options = new AgentTrafficOptions { CanaryTokens = [canary] };

        var score = AgentTrafficAnalyzer.ScoreSession(record.ClientIp, [record], options, false);

        Assert.IsTrue(score.Evidence.Count > 0);
        Assert.IsFalse(score.EvidenceText.Contains(canary));
        Assert.IsFalse(score.EvidenceText.Contains("not-for-export"));
        StringAssert.Contains(score.EvidenceText, "[REDACTED-CANARY]");
    }

    [TestMethod]
    public void HintsAloneDoNotReachBlockingTier()
    {
        var record = new AgentTrafficRecord(DateTimeOffset.UtcNow, "203.0.113.1", "GET",
            "/", "", 200, "artex-enrich/1.0 python-requests", null);
        var score = AgentTrafficAnalyzer.ScoreSession(record.ClientIp, [record], new AgentTrafficOptions(), false);
        Assert.IsTrue(score.Tier <= 2);
    }

    [TestMethod]
    public void GeneratedWafStartsInDetectionModeAndRejectsUnsafeInput()
    {
        var options = new AgentDefenseTemplateOptions();
        var policy = JsonNode.Parse(AgentDefenseTemplateGenerator.AzureFrontDoorWafPolicy(options));
        Assert.AreEqual("Detection", policy?["properties"]?["policySettings"]?["mode"]?.GetValue<string>());
        options.SinkholeUrl = "https://user:password@example.com";
        Assert.ThrowsException<ArgumentException>(() => AgentDefenseTemplateGenerator.AzureFrontDoorWafPolicy(options));
    }

    [TestMethod]
    public void FrontDoorNeverRedirectsOnUserAgentAlone()
    {
        var options = new AgentDefenseTemplateOptions { SinkholeUrl = "https://decoy.example" };
        var policy = JsonNode.Parse(AgentDefenseTemplateGenerator.AzureFrontDoorWafPolicy(options));
        var rules = policy?["properties"]?["customRules"]?["rules"]?.AsArray();
        var userAgent = rules?.First(rule => rule?["name"]?.GetValue<string>() == "ArtexAgentUserAgent");
        var honeyPath = rules?.First(rule => rule?["name"]?.GetValue<string>() == "HoneyPathRedirect");
        Assert.AreEqual("Log", userAgent?["action"]?.GetValue<string>());
        Assert.AreEqual("Redirect", honeyPath?["action"]?.GetValue<string>());
    }

    [TestMethod]
    public void GeneratedPlaybookDefaultsToDryRunAndRejectsScriptInjection()
    {
        var options = new ContainmentPlaybookOptions { UserPrincipalName = "admin@example.com" };
        var script = AgentDefenseResponseGenerator.ContainmentPlaybook(options);
        StringAssert.Contains(script, "[switch]$Execute");
        StringAssert.Contains(script, "[DRY RUN]");
        options.UserPrincipalName = "admin'; Invoke-Expression test #@example.com";
        Assert.ThrowsException<ArgumentException>(() => AgentDefenseResponseGenerator.ContainmentPlaybook(options));
    }

    [TestMethod]
    public void GeneratedPlaybookPreservesEvidenceBeforeContainment()
    {
        var script = AgentDefenseResponseGenerator.ContainmentPlaybook(new ContainmentPlaybookOptions
        {
            AppId = "00000000-0000-0000-0000-000000000001",
            UserPrincipalName = "admin@example.com",
            BlockIps = ["8.8.8.8"]
        });

        var containment = script.IndexOf("Step \"Containing app", StringComparison.Ordinal);
        Assert.IsTrue(containment > 0);
        Assert.IsTrue(script.IndexOf("Save $spCredentials", StringComparison.Ordinal) < containment);
        Assert.IsTrue(script.IndexOf("Save $userSignIns", StringComparison.Ordinal) < containment);
        StringAssert.Contains(script, "if (-not $seen.Add($Uri))");
        StringAssert.Contains(script, "if ($Execute)");
        Assert.ThrowsException<ArgumentException>(() => AgentDefenseResponseGenerator.ContainmentPlaybook(
            new ContainmentPlaybookOptions { BlockIps = ["100.64.0.1"] }));
    }

    [TestMethod]
    public async Task GraphPaginationRejectsUntrustedNextLinkBeforeSendingToken()
    {
        var handler = new FakeHandler(_ =>
            """{"value":[],"@odata.nextLink":"https://attacker.example/collect"}""");
        using var http = new HttpClient(handler);
        var client = new AgentDefenseGraphClient(http, new FakeCredential(), ["scope"]);

        async Task Consume()
        {
            await foreach (var _ in client.PagedAsync("users", false)) { }
        }

        await Assert.ThrowsExceptionAsync<AgentDefenseGraphException>(Consume);
        Assert.AreEqual(1, handler.Requests);
    }

    [TestMethod]
    public async Task GraphPaginationRejectsRepeatedLinks()
    {
        var handler = new FakeHandler(_ =>
            """{"value":[],"@odata.nextLink":"https://graph.microsoft.com/v1.0/users"}""");
        using var http = new HttpClient(handler);
        var client = new AgentDefenseGraphClient(http, new FakeCredential(), ["scope"]);

        async Task Consume()
        {
            await foreach (var _ in client.PagedAsync("users", false)) { }
        }

        await Assert.ThrowsExceptionAsync<AgentDefenseGraphException>(Consume);
        Assert.AreEqual(1, handler.Requests);
    }

    [TestMethod]
    public async Task PostureCandidatesRequireManualVerification()
    {
        var handler = new FakeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("identitySecurityDefaultsEnforcementPolicy", StringComparison.Ordinal))
                return """{"isEnabled":true}""";
            if (path.Contains("defaultAppManagementPolicy", StringComparison.Ordinal))
                return """{"isEnabled":true,"applicationRestrictions":{"passwordCredentials":[{}]}}""";
            if (path.Contains("authorizationPolicy", StringComparison.Ordinal))
                return """{"defaultUserRolePermissions":{"allowedToCreateApps":false,"permissionGrantPoliciesAssigned":[]}}""";
            if (path.Contains("servicePrincipals(appId", StringComparison.Ordinal))
                return """{"id":"00000000-0000-0000-0000-000000000001","appRoles":[]}""";
            return """{"value":[]}""";
        });
        using var http = new HttpClient(handler);
        var service = new AgentDefensePostureService(new AgentDefenseGraphClient(http, new FakeCredential(), ["scope"]));

        var findings = await service.RunAsync();

        Assert.IsTrue(findings.Any(f => f.Status == PostureStatus.Manual && f.Detail.Contains("Candidate configuration")));
        Assert.IsFalse(findings.Any(f => f.Status == PostureStatus.Pass));
    }

    [TestMethod]
    public async Task PostureDoesNotTreatAlternativeOrExcludedMfaAsUniversalCoverage()
    {
        var handler = new FakeHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/identity/conditionalAccess/policies", StringComparison.Ordinal))
                return """
                    {"value":[
                      {"state":"enabled","conditions":{"users":{"includeUsers":["All"],"excludeUsers":["exception"]},
                        "applications":{"includeApplications":["All"]},"clientAppTypes":["all"]},
                       "grantControls":{"operator":"OR","builtInControls":["mfa","compliantDevice"]}}
                    ]}
                    """;
            if (request.RequestUri.AbsolutePath.Contains("servicePrincipals(appId", StringComparison.Ordinal))
                return """{"id":"00000000-0000-0000-0000-000000000001","appRoles":[]}""";
            return """{"value":[]}""";
        });
        using var http = new HttpClient(handler);
        var service = new AgentDefensePostureService(new AgentDefenseGraphClient(http, new FakeCredential(), ["scope"]));

        var finding = (await service.RunAsync()).Single(f => f.Control == "MFA for all users");

        Assert.AreEqual(PostureStatus.Fail, finding.Status);
    }

    [TestMethod]
    public async Task PostureUsesAuditEventsRatherThanCredentialStartDates()
    {
        var now = DateTimeOffset.UtcNow;
        var addedId = "00000000-0000-0000-0000-000000000010";
        var handler = new FakeHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/auditLogs/directoryAudits", StringComparison.Ordinal))
            {
                var audit = new JsonObject
                {
                    ["category"] = "ApplicationManagement",
                    ["result"] = "success",
                    ["activityDateTime"] = now.AddDays(-1).ToString("O"),
                    ["activityDisplayName"] = "Update application - Certificates and secrets management",
                    ["targetResources"] = new JsonArray(new JsonObject
                    {
                        ["displayName"] = "Example app",
                        ["modifiedProperties"] = new JsonArray(new JsonObject
                        {
                            ["displayName"] = "KeyDescription",
                            ["oldValue"] = "[]",
                            ["newValue"] = "[\"[KeyIdentifier=" + addedId + ",KeyType=Password]\"]"
                        })
                    })
                };
                return new JsonObject { ["value"] = new JsonArray(audit) }.ToJsonString();
            }
            if (path.Contains("servicePrincipals(appId", StringComparison.Ordinal))
                return """{"id":"00000000-0000-0000-0000-000000000001","appRoles":[]}""";
            return """{"value":[]}""";
        });
        using var http = new HttpClient(handler);
        var service = new AgentDefensePostureService(new AgentDefenseGraphClient(http, new FakeCredential(), ["scope"]));

        var finding = (await service.RunAsync()).Single(f => f.Control == "Credentials added in the last 14 days");

        Assert.AreEqual(PostureStatus.Warn, finding.Status);
        StringAssert.Contains(finding.Detail, "1 credential addition");
        StringAssert.Contains(finding.Detail, "retention");
    }

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.UtcNow.AddMinutes(5));

        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class FakeHandler(Func<HttpRequestMessage, string> response) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(response(request), Encoding.UTF8, "application/json")
            });
        }
    }
}
