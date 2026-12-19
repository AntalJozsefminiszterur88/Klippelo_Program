using System.Net;
using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Network;

namespace Klipper.Tests;

public sealed class ClipUploadServiceTests : IDisposable
{
    private readonly string root = Path.Combine(
        Path.GetTempPath(), "klipper-batch-client-tests", Guid.NewGuid().ToString("N"));

    public ClipUploadServiceTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task StagesAllFilesThenCommitsTheBatch()
    {
        var first = await CreateFileAsync("first.mp4", "first-video");
        var second = await CreateFileAsync("second.mp4", "second-video");
        var requests = new List<string>();
        var stagedBodies = new List<string>();

        var factory = new Factory(async (request, token) =>
        {
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("test-klipper-secret", request.Headers.Authorization?.Parameter);
            requests.Add(request.RequestUri!.AbsolutePath);

            if (requests.Count == 1)
            {
                using var manifest = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                var clips = manifest.RootElement.GetProperty("clips");
                Assert.Equal(2, clips.GetArrayLength());
                Assert.Equal("Edison találmánya", clips[0].GetProperty("name").GetString());
                Assert.Equal(new[] { 2, 3 }, clips[0].GetProperty("tags").EnumerateArray().Select(x => x.GetInt32()));
                return Json(HttpStatusCode.OK, "{\"receivedHashes\":[],\"committed\":false}");
            }

            if (requests.Count is 2 or 3)
            {
                var multipart = Assert.IsType<MultipartFormDataContent>(request.Content);
                var video = Assert.Single(multipart);
                Assert.Equal("video/mp4", video.Headers.ContentType?.MediaType);
                stagedBodies.Add(await video.ReadAsStringAsync(token));
                return Json(HttpStatusCode.OK, "{\"received\":true}");
            }

            return Json(HttpStatusCode.OK, "{\"receivedHashes\":[],\"committed\":true}");
        });

        var files = new[]
        {
            new ClipUploadFile(first, new string('a', 40), "Edison találmánya", 2, 3),
            new ClipUploadFile(second, new string('b', 40), "Másik klip", 2, null),
        };

        await new ClipUploadService(factory, new FixedHashes(), TestAuth()).UploadAsync("https://example.test", files);

        Assert.Equal(new[] { "first-video", "second-video" }, stagedBodies);
        Assert.EndsWith("/commit", requests[^1]);
        Assert.Equal(4, requests.Count);
    }

    [Fact]
    public async Task ResumeSkipsFilesAlreadyReceivedByTheSameBatch()
    {
        var first = await CreateFileAsync("first.mp4", "first-video");
        var second = await CreateFileAsync("second.mp4", "second-video");
        var firstHash = new string('a', 40);
        var requests = new List<string>();
        var factory = new Factory((request, _) =>
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            if (requests.Count == 1)
                return Task.FromResult(Json(HttpStatusCode.OK,
                    $"{{\"receivedHashes\":[\"{firstHash}\"],\"committed\":false}}"));
            if (request.RequestUri.AbsolutePath.EndsWith("/commit"))
                return Task.FromResult(Json(HttpStatusCode.OK, "{\"receivedHashes\":[],\"committed\":true}"));
            return Task.FromResult(Json(HttpStatusCode.OK, "{\"received\":true}"));
        });

        await new ClipUploadService(factory, new FixedHashes(), TestAuth()).UploadAsync("https://example.test", new[]
        {
            new ClipUploadFile(first, firstHash, "Első"),
            new ClipUploadFile(second, new string('b', 40), "Második"),
        });

        Assert.Equal(3, requests.Count);
        Assert.DoesNotContain(requests, path => path.EndsWith(firstHash));
    }

    [Fact]
    public async Task FullClientRestartReusesStableBatchIdAndCanonicalManifestOrder()
    {
        var first = await CreateFileAsync("first.mp4", "first-video");
        var second = await CreateFileAsync("second.mp4", "second-video");
        var requests = new List<string>();
        var manifests = new List<string[]>();
        var factory = new Factory(async (request, token) =>
        {
            requests.Add(request.RequestUri!.AbsolutePath);
            using var manifest = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            manifests.Add(manifest.RootElement.GetProperty("clips").EnumerateArray()
                .Select(clip => clip.GetProperty("hash").GetString()!).ToArray());
            return Json(HttpStatusCode.OK, "{\"receivedHashes\":[],\"committed\":true}");
        });
        var firstHash = new string('a', 40);
        var secondHash = new string('b', 40);
        var service = new ClipUploadService(factory, new FixedHashes(), TestAuth());

        await service.UploadAsync("https://example.test", new[]
        {
            new ClipUploadFile(second, secondHash, "Második", 3, 2),
            new ClipUploadFile(first, firstHash, "Első", 2, 3),
        });
        await new ClipUploadService(factory, new FixedHashes(), TestAuth()).UploadAsync("https://example.test", new[]
        {
            new ClipUploadFile(first, firstHash, "Első", 2, 3),
            new ClipUploadFile(second, secondHash, "Második", 3, 2),
        });

        Assert.Equal(2, requests.Count);
        Assert.Equal(requests[0], requests[1]);
        Assert.Equal(new[] { firstHash, secondHash }, manifests[0]);
        Assert.Equal(manifests[0], manifests[1]);
    }

    [Fact]
    public async Task LostCommitResponseIsAcceptedOnlyWhenEveryHashExistsOnServer()
    {
        var file = await CreateFileAsync("clip.mp4", "video");
        var hash = new string('c', 40);
        var factory = new Factory((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/commit"))
                throw new HttpRequestException("response lost");
            if (request.Content is MultipartFormDataContent)
                return Task.FromResult(Json(HttpStatusCode.OK, "{\"received\":true}"));
            return Task.FromResult(Json(HttpStatusCode.OK, "{\"receivedHashes\":[],\"committed\":false}"));
        });
        var hashes = new FixedHashes(hash);

        await new ClipUploadService(factory, hashes, TestAuth()).UploadAsync("https://example.test",
            new[] { new ClipUploadFile(file, hash, "Klip") });

        Assert.True(hashes.Calls > 0);
    }

    [Fact]
    public async Task PermanentHttpFailureIncludesStatusAndResponseDetail()
    {
        var file = await CreateFileAsync("clip.mp4", "video");
        var factory = new Factory((_, _) => Task.FromResult(
            new HttpResponseMessage(HttpStatusCode.RequestEntityTooLarge)
            {
                Content = new StringContent("file too large"),
            }));

        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new ClipUploadService(factory, new FixedHashes(), TestAuth()).UploadAsync("https://example.test",
                new[] { new ClipUploadFile(file, new string('d', 40), "Klip") }));

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, error.StatusCode);
        Assert.Contains("file too large", error.Message);
    }

    [Fact]
    public async Task CallerCancellationIsNotRetried()
    {
        var file = await CreateFileAsync("clip.mp4", "video");
        using var cancellation = new CancellationTokenSource();
        var calls = 0;
        var factory = new Factory(async (_, token) =>
        {
            calls++;
            cancellation.Cancel();
            await Task.Delay(Timeout.Infinite, token);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new ClipUploadService(factory, new FixedHashes(), TestAuth()).UploadAsync("https://example.test",
                new[] { new ClipUploadFile(file, new string('e', 40), "Klip") }, cancellation.Token));

        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task UploadThrowsWhenSecretIsMissing()
    {
        var file = await CreateFileAsync("clip.mp4", "video");
        var calls = 0;
        var factory = new Factory((_, _) =>
        {
            calls++;
            return Task.FromResult(Json(HttpStatusCode.OK, "{}"));
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new ClipUploadService(factory, new FixedHashes(), new KlipperApiAuth((string?)null)).UploadAsync(
                "https://example.test",
                new[] { new ClipUploadFile(file, new string('f', 40), "Klip") }));

        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task ServerHashServiceSendsBearerSecretOnHashesAndSyncMetadata()
    {
        var seen = new List<(string Path, string? Scheme, string? Parameter)>();
        using var client = new HttpClient(new Handler((request, _) =>
        {
            seen.Add((request.RequestUri!.AbsolutePath, request.Headers.Authorization?.Scheme, request.Headers.Authorization?.Parameter));
            if (request.RequestUri.AbsolutePath.EndsWith("/get-uploaded-hashes"))
            {
                return Task.FromResult(Json(HttpStatusCode.OK, "[\"abc123\"]"));
            }

            return Task.FromResult(Json(HttpStatusCode.OK, "{\"abc123\":{\"name\":\"Klip\",\"tags\":[{\"id\":2,\"name\":\"Balázs\"}]}}"));
        }));

        var service = new ServerHashService(client, new KlipperApiAuth("sync-secret-123"));
        var hashes = await service.GetUploadedHashesAsync("https://example.test");
        var metadata = await service.GetUploadedMetadataAsync("https://example.test");

        Assert.Contains("abc123", hashes);
        Assert.True(metadata.ContainsKey("abc123"));
        Assert.Equal(2, seen.Count);
        Assert.Equal(("/api/videos/get-uploaded-hashes", "Bearer", "sync-secret-123"), seen[0]);
        Assert.Equal(("/api/videos/sync-metadata", "Bearer", "sync-secret-123"), seen[1]);
    }

    [Fact]
    public async Task ReadSecretFromEnvFileSupportsPlainQuotedAndExportedLines()
    {
        var quotedEnv = await CreateFileAsync("quoted.env", "# Comment\nOTHER=1\nexport KLIPPER_API_SECRET=\"quoted-secret\"\n");
        var singleEnv = await CreateFileAsync("single.env", "KLIPPER_API_SECRET='single-secret'\n");
        var plainEnv = await CreateFileAsync("plain.env", "KLIPPER_API_SECRET=plain-secret\n");
        var emptyEnv = await CreateFileAsync("empty.env", "# nothing here\nKLIPPER_API_SECRET=   \n");

        Assert.Equal("quoted-secret", KlipperApiAuth.ReadSecretFromEnvFile(quotedEnv));
        Assert.Equal("single-secret", KlipperApiAuth.ReadSecretFromEnvFile(singleEnv));
        Assert.Equal("plain-secret", KlipperApiAuth.ReadSecretFromEnvFile(plainEnv));
        Assert.Null(KlipperApiAuth.ReadSecretFromEnvFile(emptyEnv));
    }

    [Fact]
    public async Task PreservesUploaderTagAsFirstTagInManifest()
    {
        var clipPath = await CreateFileAsync("clip.mp4", "video-content");
        int[]? sentTags = null;

        var factory = new Factory(async (request, token) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/commit", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, "{\"receivedHashes\":[],\"committed\":true}");
            }

            if (request.Content is MultipartFormDataContent)
            {
                return Json(HttpStatusCode.OK, "{\"received\":true}");
            }

            using var manifest = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            sentTags = manifest.RootElement
                .GetProperty("clips")[0]
                .GetProperty("tags")
                .EnumerateArray()
                .Select(x => x.GetInt32())
                .ToArray();
            return Json(HttpStatusCode.OK, "{\"receivedHashes\":[],\"committed\":false}");
        });

        await new ClipUploadService(factory, new FixedHashes(), TestAuth()).UploadAsync(
            "https://example.test",
            [new ClipUploadFile(clipPath, new string('c', 40), "Klip", UploaderTagId: 120, SubjectTagId: 41)]);

        Assert.Equal(new[] { 120, 41 }, sentTags);
    }

    [Fact]
    public void KlipperApiAuth_SaveSecret_PersistsMasksAndPreservesOtherLines()
    {
        var appDataDir = Path.Combine(root, "appdata-secret");
        var appData = new Klipper.Infrastructure.Utilities.AppDataPaths(appDataDir);
        Directory.CreateDirectory(appDataDir);
        var envPath = Path.Combine(appDataDir, ".env");
        File.WriteAllText(envPath, "OTHER_VAR=hello-world\nKLIPPER_API_SECRET=old-secret\n");

        var auth = new KlipperApiAuth(appData);
        auth.SaveSecret("  dummy-secret-9999\r\n");

        Assert.True(auth.HasSecret());
        Assert.Equal("dumm••••9999", auth.GetMaskedPreview());
        Assert.Equal("Bearer dummy-secret-9999", auth.CreateBearerHeader().ToString());

        var lines = File.ReadAllLines(envPath);
        Assert.Contains("OTHER_VAR=hello-world", lines);
        Assert.Contains("KLIPPER_API_SECRET=dummy-secret-9999", lines);
        Assert.DoesNotContain("KLIPPER_API_SECRET=old-secret", lines);

        auth.SaveSecret(null);
        var clearedLines = File.ReadAllLines(envPath);
        Assert.Contains("OTHER_VAR=hello-world", clearedLines);
        Assert.DoesNotContain(clearedLines, line => line.StartsWith("KLIPPER_API_SECRET=", StringComparison.Ordinal));
    }

    [Fact]
    public void KlipperApiAuth_SaveSecret_DeletesEmptyEnvFileWhenCleared()
    {
        var appDataDir = Path.Combine(root, "appdata-empty-secret");
        var appData = new Klipper.Infrastructure.Utilities.AppDataPaths(appDataDir);
        var auth = new KlipperApiAuth(appData);

        auth.SaveSecret("dummy-secret-12345");
        var envPath = Path.Combine(appDataDir, ".env");
        Assert.True(File.Exists(envPath));

        auth.SaveSecret("   ");
        Assert.False(File.Exists(envPath));
    }

    private static KlipperApiAuth TestAuth() => new("test-klipper-secret");

    private async Task<string> CreateFileAsync(string name, string contents)
    {
        var path = Path.Combine(root, name);
        await File.WriteAllTextAsync(path, contents);
        return path;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status)
    {
        Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
    };

    private sealed class FixedHashes(params string[] hashes) : IServerHashService
    {
        public int Calls { get; private set; }

        public Task<IReadOnlySet<string>> GetUploadedHashesAsync(
            string serverUrl, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(hashes));
        }

        public Task<IReadOnlyDictionary<string, RemoteVideoMetadata>> GetUploadedMetadataAsync(
            string serverUrl, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }

    private sealed class Factory(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name)
        {
            Assert.Equal(ClipUploadService.ClientName, name);
            return new HttpClient(new Handler(send)) { Timeout = TimeSpan.FromSeconds(10) };
        }
    }

    private sealed class Handler(
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken) => send(request, cancellationToken);
    }
}
