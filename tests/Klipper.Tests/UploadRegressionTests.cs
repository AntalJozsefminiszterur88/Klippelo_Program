using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Composition;
using Klipper.Infrastructure.Export;
using Klipper.Infrastructure.Hashing;
using Klipper.Infrastructure.Network;
using Microsoft.Extensions.DependencyInjection;

namespace Klipper.Tests;

public sealed class UploadRegressionTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-upload-tests", Guid.NewGuid().ToString("N"));
    private readonly FakeServer server = new();
    private readonly FakeUpload upload = new();

    public UploadRegressionTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    private async Task<ClipExportRequest> RequestAsync()
    {
        var path = Path.Combine(root, "source.mp4");
        var start = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true, UseShellExecute = false };
        foreach (var arg in new[] { "-v", "error", "-f", "lavfi", "-i", "color=size=16x16:rate=1", "-t", "1", "-c:v", "mpeg4", "-y", path })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await error);
        var info = new FileInfo(path);
        var clip = new ClipFile(root, path, "source.mp4", "", "source.mp4", ".mp4", info.Length, info.LastWriteTimeUtc);
        return new(root, Path.Combine(root, "export"), "https://example.test", [new(clip, "Test clip", 2, 3)]);
    }

    private FfmpegClipExportService Exporter() => new(new FixedHash(), server, upload);

    [Fact]
    public async Task FailedUploadIsCountedAndCompletedExportIsReusedAfterRestart()
    {
        var request = await RequestAsync();
        upload.Action = (_, _) => throw new HttpRequestException("forbidden", null, HttpStatusCode.Forbidden);
        var first = await Exporter().ExportAsync(request);
        Assert.Equal(1, first.FailedCount);
        Assert.Equal(0, first.UploadedCount);
        var path = Assert.Single(upload.Paths);
        Assert.True(File.Exists(path));
        var modified = File.GetLastWriteTimeUtc(path);
        upload.Action = (files, _) => { Assert.Equal(path, files[0].FilePath); Assert.Equal(modified, File.GetLastWriteTimeUtc(files[0].FilePath)); return Task.CompletedTask; };
        var second = await Exporter().ExportAsync(request);
        Assert.Equal(1, second.UploadedCount);
        Assert.Equal(0, second.FailedCount);
        Assert.Contains(second.Messages, m => m.StartsWith("ÚJRAFELHASZNÁLÁS"));
        Assert.False(File.Exists(path));
        Assert.False(File.Exists(path + ".klipper.json"));
    }

    [Fact]
    public async Task CancellationPropagatesAndDoesNotRetry()
    {
        var request = await RequestAsync();
        using var cts = new CancellationTokenSource();
        upload.Action = (_, token) => { cts.Cancel(); token.ThrowIfCancellationRequested(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Exporter().ExportAsync(request, cts.Token));
        Assert.Single(upload.Paths);
        Assert.True(File.Exists(upload.Paths[0]));
    }

    [Fact]
    public async Task ServerDeletionIsRespectedOnNextExport()
    {
        var request = await RequestAsync();
        var exporter = Exporter();
        server.Hashes.Add("hash");
        Assert.Equal(1, (await exporter.ExportAsync(request)).AlreadyUploadedCount);
        Assert.Empty(upload.Paths);
        server.Hashes.Clear();
        Assert.Equal(1, (await exporter.ExportAsync(request)).UploadedCount);
    }

    [Fact]
    public async Task BatchWithTwoClipsIsSentTogetherOnlyAfterBothExportsFinish()
    {
        var request = await RequestAsync();
        var second = request.Clips[0] with { CustomName = "Second clip", Clip = request.Clips[0].Clip with { FullPath = Path.Combine(root, "second.mp4"), FileName = "second.mp4" } };
        File.Copy(request.Clips[0].Clip.FullPath, second.Clip.FullPath);
        upload.Action = (files, _) =>
        {
            Assert.Equal(2, files.Count);
            Assert.All(files, file => Assert.True(File.Exists(file.FilePath)));
            return Task.CompletedTask;
        };
        var result = await Exporter().ExportAsync(request with { Clips = [request.Clips[0], second] });
        Assert.Equal(2, result.UploadedCount);
        Assert.Equal(1, upload.Calls);
    }

    [Fact]
    public async Task FailedSecondExportPreventsUploadingTheFirst()
    {
        var request = await RequestAsync();
        var badPath = Path.Combine(root, "bad.mp4");
        await File.WriteAllTextAsync(badPath, "not a video");
        var second = request.Clips[0] with { CustomName = "Bad clip", Clip = request.Clips[0].Clip with { FullPath = badPath, FileName = "bad.mp4" } };
        var result = await Exporter().ExportAsync(request with { Clips = [request.Clips[0], second] });
        Assert.Equal(0, result.UploadedCount);
        Assert.Equal(0, upload.Calls);
        Assert.Equal(1, result.FailedCount);
        Assert.Contains(result.Messages, m => m.StartsWith("CSOMAG MEGSZAKÍTVA"));
    }

    [Fact]
    public async Task FailedBatchKeepsEveryExportAndReportsNoSuccessfulUploads()
    {
        var request = await RequestAsync();
        var second = request.Clips[0] with { CustomName = "Second clip", Clip = request.Clips[0].Clip with { FullPath = Path.Combine(root, "second.mp4"), FileName = "second.mp4" } };
        File.Copy(request.Clips[0].Clip.FullPath, second.Clip.FullPath);
        upload.Action = (_, _) => throw new HttpRequestException("offline");
        var result = await Exporter().ExportAsync(request with { Clips = [request.Clips[0], second] });
        Assert.Equal(0, result.UploadedCount);
        Assert.Equal(2, result.FailedCount);
        Assert.All(upload.Paths, path => Assert.True(File.Exists(path)));
    }

    [Fact]
    public async Task LocalExportDoesNotUpload()
    {
        var request = await RequestAsync();
        var result = await Exporter().ExportAsync(request with { ServerUrl = "", SkipServerUploadedCheck = true });
        Assert.Equal(1, result.ExportedCount);
        Assert.Equal(0, result.UploadedCount);
        Assert.Empty(upload.Paths);
    }

    [Fact]
    public void UploadClientHasDedicatedTimeout()
    {
        using var provider = new ServiceCollection().AddKlipperInfrastructure().BuildServiceProvider();
        using var client = provider.GetRequiredService<IHttpClientFactory>().CreateClient(ClipUploadService.ClientName);
        Assert.Equal(TimeSpan.FromMinutes(30), client.Timeout);
        Assert.IsType<FfmpegClipExportService>(provider.GetRequiredService<IClipExportService>());
    }

    [Fact]
    public async Task HashRemainsCompatibleAndCacheInvalidatesForChangedFiles()
    {
        var path = Path.Combine(root, "hash.mp4");
        var bytes = new byte[5 * 1024 * 1024 + 10];
        Random.Shared.NextBytes(bytes);
        await File.WriteAllBytesAsync(path, bytes);
        var service = new PartialSha1HashService(Path.Combine(root, "hash-cache"));
        var expected = Convert.ToHexString(SHA1.HashData(bytes.AsSpan(0, 5 * 1024 * 1024))).ToLowerInvariant();
        Assert.Equal(expected, await service.ComputeHashAsync(path));
        Assert.Equal(expected, await service.ComputeHashAsync(path));
        bytes[0] ^= 255;
        await File.WriteAllBytesAsync(path, bytes);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
        Assert.NotEqual(expected, await service.ComputeHashAsync(path));
        File.Delete(path);
        Assert.Null(await service.ComputeHashAsync(path));
    }

    private sealed class FixedHash : IHashService
    {
        public Task<string?> ComputeHashAsync(string filePath, CancellationToken cancellationToken = default) => Task.FromResult<string?>(Path.GetFileName(filePath) == "source.mp4" ? "hash" : "second-hash");
    }
    private sealed class FakeServer : IServerHashService
    {
        public HashSet<string> Hashes { get; } = [];
        public Task<IReadOnlySet<string>> GetUploadedHashesAsync(string serverUrl, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(Hashes));
        public Task<IReadOnlyDictionary<string, RemoteVideoMetadata>> GetUploadedMetadataAsync(string serverUrl, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }
    private sealed class FakeUpload : IClipUploadService
    {
        public List<string> Paths { get; } = [];
        public Func<IReadOnlyList<ClipUploadFile>, CancellationToken, Task> Action { get; set; } = (_, _) => Task.CompletedTask;
        public int Calls { get; private set; }
        public Task UploadAsync(string serverUrl, IReadOnlyList<ClipUploadFile> files,
            CancellationToken cancellationToken = default,
            IProgress<ClipUploadProgress>? progress = null)
        {
            Calls++;
            Paths.AddRange(files.Select(file => file.FilePath));
            return Action(files, cancellationToken);
        }
    }
}
