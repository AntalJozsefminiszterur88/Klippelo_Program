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

        await new ClipUploadService(factory, new FixedHashes()).UploadAsync("https://example.test", files);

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

        await new ClipUploadService(factory, new FixedHashes()).UploadAsync("https://example.test", new[]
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
        var service = new ClipUploadService(factory, new FixedHashes());

        await service.UploadAsync("https://example.test", new[]
        {
            new ClipUploadFile(second, secondHash, "Második", 3, 2),
            new ClipUploadFile(first, firstHash, "Első", 2, 3),
        });
        await new ClipUploadService(factory, new FixedHashes()).UploadAsync("https://example.test", new[]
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

        await new ClipUploadService(factory, hashes).UploadAsync("https://example.test",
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
            new ClipUploadService(factory, new FixedHashes()).UploadAsync("https://example.test",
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
            new ClipUploadService(factory, new FixedHashes()).UploadAsync("https://example.test",
                new[] { new ClipUploadFile(file, new string('e', 40), "Klip") }, cancellation.Token));

        Assert.Equal(1, calls);
    }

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
