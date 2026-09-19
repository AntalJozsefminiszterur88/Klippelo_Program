using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Scanning;
using Klipper.Infrastructure.Hashing;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class ClipWorkspaceServiceTests
{
    [Fact]
    public async Task ExportNamedClipsAsync_WhenForceLocalExport_PassesSkipServerCheckToExporter()
    {
        var sourceRoot = CreateTempDirectory();
        var exportRoot = CreateTempDirectory();

        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceRoot, "latest.mp4"), "video");

            var settingsStore = new FakeAppSettingsStore(new AppSettings(
                SourceRootPath: sourceRoot,
                ExportRootPath: exportRoot,
                ServerUrl: string.Empty));
            var annotationStore = new FakeClipAnnotationStore();
            await annotationStore.SaveAsync(
                sourceRoot,
                new ClipAnnotation("latest.mp4", "latest-clip", DateTimeOffset.UtcNow));

            var exportService = new RecordingClipExportService();
            var service = new ClipWorkspaceService(
                settingsStore,
                new FileSystemClipBrowserService(),
                annotationStore,
                exportService,
                new FakeClipTrimService(),
                new FakeThumbnailService(),
                new PartialSha1HashService(),
                new FakeServerHashService(),
                new SourceRootChangeMonitor(settingsStore));

            await service.ExportNamedClipsAsync(forceLocalExport: true);

            Assert.NotNull(exportService.LastRequest);
            Assert.True(exportService.LastRequest!.SkipServerUploadedCheck);
            Assert.Single(exportService.LastRequest.Clips);
            Assert.Equal("latest.mp4", exportService.LastRequest.Clips[0].Clip.RelativePath);
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
            Directory.Delete(exportRoot, recursive: true);
        }
    }

    [Fact]
    public async Task ExportNamedClipsAsync_WithoutServerUrl_ExportsLocally()
    {
        var sourceRoot = CreateTempDirectory();
        var exportRoot = CreateTempDirectory();

        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceRoot, "latest.mp4"), "video");

            var settingsStore = new FakeAppSettingsStore(new AppSettings(
                SourceRootPath: sourceRoot,
                ExportRootPath: exportRoot,
                ServerUrl: string.Empty));
            var annotationStore = new FakeClipAnnotationStore();
            await annotationStore.SaveAsync(
                sourceRoot,
                new ClipAnnotation("latest.mp4", "latest-clip", DateTimeOffset.UtcNow));

            var service = new ClipWorkspaceService(
                settingsStore,
                new FileSystemClipBrowserService(),
                annotationStore,
                new RecordingClipExportService(),
                new FakeClipTrimService(),
                new FakeThumbnailService(),
                new PartialSha1HashService(),
                new FakeServerHashService(),
                new SourceRootChangeMonitor(settingsStore));

            var result = await service.ExportNamedClipsAsync(forceLocalExport: false);
            Assert.Equal(1, result.ExportedCount);
            Assert.Equal(0, result.UploadedCount);
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
            Directory.Delete(exportRoot, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "klipper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeAppSettingsStore(AppSettings settings) : IAppSettingsStore
    {
        private AppSettings currentSettings = settings;

        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(currentSettings);
        }

        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            currentSettings = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClipAnnotationStore : IClipAnnotationStore
    {
        private readonly Dictionary<string, ClipAnnotation> annotations = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadAsync(
            string rootPath,
            CancellationToken cancellationToken = default)
        {
            return Task.FromResult<IReadOnlyDictionary<string, ClipAnnotation>>(
                new Dictionary<string, ClipAnnotation>(annotations, StringComparer.OrdinalIgnoreCase));
        }

        public Task SaveAsync(
            string rootPath,
            ClipAnnotation annotation,
            CancellationToken cancellationToken = default)
        {
            annotations[annotation.ClipRelativePath] = annotation;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(
            string rootPath,
            string clipRelativePath,
            CancellationToken cancellationToken = default)
        {
            annotations.Remove(clipRelativePath);
            return Task.CompletedTask;
        }
    }

    private sealed class RecordingClipExportService : IClipExportService
    {
        public ClipExportRequest? LastRequest { get; private set; }

        public Task<ClipExportResult> ExportAsync(
            ClipExportRequest request,
            CancellationToken cancellationToken = default,
            IProgress<ClipExportProgress>? progress = null)
        {
            LastRequest = request;

            return Task.FromResult(new ClipExportResult(
                RequestedCount: request.Clips.Count,
                ExportedCount: request.Clips.Count,
                AlreadyUploadedCount: 0,
                FailedCount: 0,
                FinalExportRootPath: request.ExportRootPath,
                Messages: []));
        }
    }

    private sealed class FakeClipTrimService : IClipTrimService
    {
        public Task<ClipTrimResult> TrimAsync(
            ClipTrimRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ClipTrimResult(10, 8, request.Clip.SizeBytes));
    }

    private sealed class FakeServerHashService : IServerHashService
    {
        public Task<IReadOnlySet<string>> GetUploadedHashesAsync(string serverUrl, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>());
        public Task<IReadOnlyDictionary<string, RemoteVideoMetadata>> GetUploadedMetadataAsync(string serverUrl, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyDictionary<string, RemoteVideoMetadata>>(new Dictionary<string, RemoteVideoMetadata>());
    }

    private sealed class FakeThumbnailService : IClipThumbnailService
    {
        public Task<string?> GetThumbnailPathAsync(ClipFile clip, CancellationToken cancellationToken = default)
        {
            return Task.FromResult<string?>(null);
        }
    }
}
