using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using Azure.Core;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using PlatypusTools.Core.Services.Intune;

namespace PlatypusTools.Core.Tests;

[TestClass]
public sealed class IntuneDeploymentTests
{
    private const string Tenant = "00000000-0000-0000-0000-000000000001";
    private const string App = "00000000-0000-0000-0000-000000000002";
    private const string Group = "00000000-0000-0000-0000-000000000003";
    private const string FileId = "00000000-0000-0000-0000-000000000004";

    [TestMethod]
    public async Task Win32UploadRequiresConfirmationAndUsesRenewedStorageAuthorization()
    {
        var root = NewDirectory();
        try
        {
            var package = CreatePackage(root);
            var graphWrites = 0;
            var state = "request";
            var storageQueries = new List<string>();
            using var graphHttp = new HttpClient(new Handler((request, _) =>
            {
                Assert.AreEqual("Bearer", request.Headers.Authorization?.Scheme);
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method != HttpMethod.Get) graphWrites++;
                if (request.Method == HttpMethod.Get && path.EndsWith("/mobileApps", StringComparison.Ordinal))
                    return Json("""{"value":[]}""");
                if (request.Method == HttpMethod.Post && path.EndsWith("/mobileApps", StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{App}\"}}");
                if (request.Method == HttpMethod.Post && path.EndsWith("/contentVersions", StringComparison.Ordinal))
                    return Json("""{"id":"1"}""");
                if (request.Method == HttpMethod.Post && path.EndsWith("/files", StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{FileId}\"}}");
                if (request.Method == HttpMethod.Post && path.EndsWith("/renewUpload", StringComparison.Ordinal))
                {
                    state = "renewed";
                    return Empty();
                }
                if (request.Method == HttpMethod.Post && path.EndsWith("/commit", StringComparison.Ordinal))
                {
                    state = "committed";
                    return Empty();
                }
                if (request.Method == HttpMethod.Get && path.EndsWith("/files/" + FileId, StringComparison.Ordinal))
                {
                    if (state == "committed") return Json("""{"uploadState":"commitFileSuccess"}""");
                    var renewed = state == "renewed";
                    var expiry = DateTimeOffset.UtcNow.AddMinutes(renewed ? 60 : 1).ToString("O");
                    return Json($"{{\"uploadState\":\"{(renewed ? "azureStorageUriRenewalSuccess" : "azureStorageUriRequestSuccess")}\"," +
                        $"\"azureStorageUri\":\"https://account.blob.core.windows.net/container/file?sig={(renewed ? "renewed" : "initial")}\"," +
                        $"\"azureStorageUriExpirationDateTime\":\"{expiry}\"}}");
                }
                if (request.Method == HttpMethod.Patch) return Empty();
                if (request.Method == HttpMethod.Get && path.EndsWith("/" + App, StringComparison.Ordinal))
                    return Json("""{"publishingState":"published"}""");
                throw new AssertFailedException("Unexpected Graph request: " + request.Method + " " + path);
            }));
            using var storageHttp = new HttpClient(new Handler((request, _) =>
            {
                Assert.IsNull(request.Headers.Authorization);
                storageQueries.Add(request.RequestUri!.Query);
                return Empty();
            }));
            var service = new IntuneWin32UploadService(new IntuneGraphClient(graphHttp, new FakeCredential()), storageHttp);
            var preview = await service.PreviewAsync(Options(package));
            Assert.AreEqual(0, graphWrites);
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(async () => await service.UploadAsync(preview, false));
            Assert.AreEqual(0, graphWrites);

            var appId = await service.UploadAsync(preview, true);

            Assert.AreEqual(App, appId);
            Assert.AreEqual(2, storageQueries.Count);
            Assert.IsTrue(storageQueries.All(query => query.Contains("sig=renewed", StringComparison.Ordinal)));
            Assert.IsTrue(storageQueries.Any(query => query.Contains("comp=blocklist", StringComparison.Ordinal)));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task Win32UploadRejectsUntrustedStorageAndReportsPartialApp()
    {
        var root = NewDirectory();
        try
        {
            var package = CreatePackage(root);
            using var graphHttp = new HttpClient(new Handler((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method == HttpMethod.Get && path.EndsWith("/mobileApps", StringComparison.Ordinal))
                    return Json("""{"value":[]}""");
                if (request.Method == HttpMethod.Post && path.EndsWith("/mobileApps", StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{App}\"}}");
                if (request.Method == HttpMethod.Post && path.EndsWith("/contentVersions", StringComparison.Ordinal))
                    return Json("""{"id":"1"}""");
                if (request.Method == HttpMethod.Post && path.EndsWith("/files", StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{FileId}\"}}");
                return Json($"{{\"uploadState\":\"azureStorageUriRequestSuccess\",\"azureStorageUri\":\"https://attacker.example/file?sig=secret\"," +
                    $"\"azureStorageUriExpirationDateTime\":\"{DateTimeOffset.UtcNow.AddHours(1):O}\"}}");
            }));
            var storageRequests = 0;
            using var storageHttp = new HttpClient(new Handler((_, _) => { storageRequests++; return Empty(); }));
            var service = new IntuneWin32UploadService(new IntuneGraphClient(graphHttp, new FakeCredential()), storageHttp);
            var preview = await service.PreviewAsync(Options(package));

            var error = await Assert.ThrowsExceptionAsync<IntuneUploadException>(async () => await service.UploadAsync(preview, true));

            Assert.AreEqual(App, error.AppId);
            Assert.AreEqual(0, storageRequests);
            Assert.IsFalse(error.Message.Contains("sig=secret", StringComparison.Ordinal));
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task ChangedPackageIsRejectedBeforeTenantWrites()
    {
        var root = NewDirectory();
        try
        {
            var package = CreatePackage(root);
            var writes = 0;
            using var graphHttp = new HttpClient(new Handler((request, _) =>
            {
                if (request.Method != HttpMethod.Get) writes++;
                return Json("""{"value":[]}""");
            }));
            using var storageHttp = new HttpClient(new Handler((_, _) => Empty()));
            var service = new IntuneWin32UploadService(new IntuneGraphClient(graphHttp, new FakeCredential()), storageHttp);
            var preview = await service.PreviewAsync(Options(package));
            File.AppendAllText(package, "changed");

            await Assert.ThrowsExceptionAsync<InvalidOperationException>(async () => await service.UploadAsync(preview, true));
            Assert.AreEqual(0, writes);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task AssignmentPreviewIsReadOnlyAndApplyAddsOnlyConfirmedRows()
    {
        var root = NewDirectory();
        try
        {
            var manifest = CreateManifest(root);
            var posts = new List<(string Path, string Body)>();
            using var http = new HttpClient(new Handler((request, body) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method == HttpMethod.Post)
                {
                    posts.Add((path, body ?? ""));
                    return Json("""{"id":"assignment"}""");
                }
                if (path.EndsWith("/mobileApps", StringComparison.Ordinal))
                    return Json($"{{\"value\":[{{\"id\":\"{App}\",\"displayName\":\"Sample app\",\"description\":\"Sample description\",\"@odata.type\":\"#microsoft.graph.winGetApp\"}}]}}");
                if (path.EndsWith("/groups/" + Group, StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{Group}\",\"displayName\":\"Devices\"}}");
                if (path.EndsWith("/assignments", StringComparison.Ordinal))
                    return Json("""{"value":[]}""");
                if (path.EndsWith("/mobileApps/" + App, StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{App}\",\"displayName\":\"Sample app\",\"description\":\"Sample description\",\"@odata.type\":\"#microsoft.graph.winGetApp\"}}");
                throw new AssertFailedException("Unexpected request: " + path);
            }));
            var service = new IntuneStoreAssignmentService(new IntuneGraphClient(http, new FakeCredential()));
            var preview = await service.PreviewAsync(Tenant, manifest, "symbolic=" + Group);
            Assert.AreEqual("Ready", preview.Rows[0].Status);
            Assert.AreEqual("Sample description", preview.Rows[0].AppDescription);
            Assert.AreEqual(0, posts.Count);
            await Assert.ThrowsExceptionAsync<InvalidOperationException>(async () => await service.ApplyAsync(preview, [1], false));
            Assert.AreEqual(0, posts.Count);

            var applied = await service.ApplyAsync(preview, [1], true);

            CollectionAssert.AreEqual(new[] { 1 }, applied.ToArray());
            Assert.AreEqual(1, posts.Count);
            StringAssert.EndsWith(posts[0].Path, "/assignments");
            var body = JsonNode.Parse(posts[0].Body)!;
            Assert.AreEqual("uninstall", body["intent"]?.GetValue<string>());
            Assert.AreEqual(Group, body["target"]?["groupId"]?.GetValue<string>());
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task AssignmentApplyRejectsStalePreviewBeforeWriting()
    {
        var root = NewDirectory();
        try
        {
            var manifest = CreateManifest(root);
            var changed = false;
            var writes = 0;
            using var http = new HttpClient(new Handler((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method != HttpMethod.Get) { writes++; return Empty(); }
                if (path.EndsWith("/mobileApps", StringComparison.Ordinal))
                    return Json($"{{\"value\":[{{\"id\":\"{App}\",\"displayName\":\"Sample app\",\"@odata.type\":\"#microsoft.graph.winGetApp\"}}]}}");
                if (path.EndsWith("/groups/" + Group, StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{Group}\",\"displayName\":\"Devices\"}}");
                if (path.EndsWith("/assignments", StringComparison.Ordinal))
                    return Json(changed
                        ? $"{{\"value\":[{{\"intent\":\"required\",\"target\":{{\"@odata.type\":\"#microsoft.graph.groupAssignmentTarget\",\"groupId\":\"{Group}\"}}}}]}}"
                        : """{"value":[]}""");
                return Json($"{{\"id\":\"{App}\",\"displayName\":\"Sample app\",\"@odata.type\":\"#microsoft.graph.winGetApp\"}}");
            }));
            var service = new IntuneStoreAssignmentService(new IntuneGraphClient(http, new FakeCredential()));
            var preview = await service.PreviewAsync(Tenant, manifest, "symbolic=" + Group);
            changed = true;

            await Assert.ThrowsExceptionAsync<InvalidOperationException>(async () => await service.ApplyAsync(preview, [1], true));
            Assert.AreEqual(0, writes);
        }
        finally { Directory.Delete(root, true); }
    }

    [TestMethod]
    public async Task AssignmentApplyRejectsChangedDescriptionBeforeWriting()
    {
        var root = NewDirectory();
        try
        {
            var manifest = CreateManifest(root);
            var writes = 0;
            using var http = new HttpClient(new Handler((request, _) =>
            {
                var path = request.RequestUri!.AbsolutePath;
                if (request.Method != HttpMethod.Get) { writes++; return Empty(); }
                if (path.EndsWith("/mobileApps", StringComparison.Ordinal))
                    return Json($"{{\"value\":[{{\"id\":\"{App}\",\"displayName\":\"Sample app\",\"description\":\"Original\",\"@odata.type\":\"#microsoft.graph.winGetApp\"}}]}}");
                if (path.EndsWith("/groups/" + Group, StringComparison.Ordinal))
                    return Json($"{{\"id\":\"{Group}\",\"displayName\":\"Devices\"}}");
                if (path.EndsWith("/assignments", StringComparison.Ordinal))
                    return Json("""{"value":[]}""");
                return Json($"{{\"id\":\"{App}\",\"displayName\":\"Sample app\",\"description\":\"Changed\",\"@odata.type\":\"#microsoft.graph.winGetApp\"}}");
            }));
            var service = new IntuneStoreAssignmentService(new IntuneGraphClient(http, new FakeCredential()));
            var preview = await service.PreviewAsync(Tenant, manifest, "symbolic=" + Group);

            await Assert.ThrowsExceptionAsync<InvalidOperationException>(async () => await service.ApplyAsync(preview, [1], true));
            Assert.AreEqual(0, writes);
        }
        finally { Directory.Delete(root, true); }
    }

    private static IntuneWin32Options Options(string package) => new(
        Tenant, package, "Sample app", "Test description", "Example publisher",
        "setup.exe /install", "setup.exe /uninstall", "system", "x64", "Windows10_20H2",
        "File", @"C:\Program Files\Sample", "sample.exe", "");

    private static string NewDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "platypus-intune-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static string CreatePackage(string root)
    {
        var path = Path.Combine(root, "sample.intunewin");
        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        using (var payload = archive.CreateEntry("IntuneWinPackage/Contents/payload.intunewin").Open())
            payload.Write([1, 2, 3, 4]);
        var b32 = Convert.ToBase64String(new byte[32]);
        var b16 = Convert.ToBase64String(new byte[16]);
        using var metadata = new StreamWriter(archive.CreateEntry("IntuneWinPackage/Metadata/Detection.xml").Open());
        metadata.Write($"""
            <ApplicationInfo><FileName>payload.intunewin</FileName><SetupFile>setup.exe</SetupFile>
            <UnencryptedContentSize>4</UnencryptedContentSize><EncryptionInfo>
            <EncryptionKey>{b32}</EncryptionKey><MacKey>{b32}</MacKey><InitializationVector>{b16}</InitializationVector>
            <Mac>{b32}</Mac><ProfileIdentifier>ProfileVersion1</ProfileIdentifier><FileDigest>{b32}</FileDigest>
            <FileDigestAlgorithm>SHA256</FileDigestAlgorithm></EncryptionInfo></ApplicationInfo>
            """);
        return path;
    }

    private static string CreateManifest(string root)
    {
        var path = Path.Combine(root, "assignments.json");
        File.WriteAllText(path, """[{"packageName":"Sample app","groupIdToAdd":"symbolic","assignmentType":"uninstall","licenseType":"User"}]""");
        return path;
    }

    private static HttpResponseMessage Json(string content) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(content, Encoding.UTF8, "application/json")
    };

    private static HttpResponseMessage Empty() => new(HttpStatusCode.NoContent);

    private sealed class FakeCredential : TokenCredential
    {
        public override AccessToken GetToken(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            new("test-token", DateTimeOffset.UtcNow.AddMinutes(5));
        public override ValueTask<AccessToken> GetTokenAsync(TokenRequestContext requestContext, CancellationToken cancellationToken) =>
            ValueTask.FromResult(GetToken(requestContext, cancellationToken));
    }

    private sealed class Handler(Func<HttpRequestMessage, string?, HttpResponseMessage> response) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return response(request, body);
        }
    }
}
