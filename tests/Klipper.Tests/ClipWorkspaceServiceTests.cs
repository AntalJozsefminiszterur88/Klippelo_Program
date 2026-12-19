using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Scanning;
using Klipper.Infrastructure.Hashing;
using Klipper.Infrastructure.Settings;
using Klipper.Infrastructure.Utilities;
using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;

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
            var service = CreateWorkspaceService(
                settingsStore,
                new FileSystemClipBrowserService(),
                annotationStore,
                exportService,
                new FakeClipTrimService(),
                new FakeThumbnailService(),
                new PartialSha1HashService(),
                new FakeServerHashService(),
                new SourceRootChangeMonitor(settingsStore),
                new FakeClipTrashService());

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

            var service = CreateWorkspaceService(
                settingsStore,
                new FileSystemClipBrowserService(),
                annotationStore,
                new RecordingClipExportService(),
                new FakeClipTrimService(),
                new FakeThumbnailService(),
                new PartialSha1HashService(),
                new FakeServerHashService(),
                new SourceRootChangeMonitor(settingsStore),
                new FakeClipTrashService());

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

    [Fact]
    public async Task ExportNamedClipsAsync_WithServerUrlAndEmptyExportRoot_AllowsUploadAndEnablesCanExport()
    {
        var sourceRoot = CreateTempDirectory();

        try
        {
            await File.WriteAllTextAsync(Path.Combine(sourceRoot, "latest.mp4"), "video");

            var settingsStore = new FakeAppSettingsStore(new AppSettings(
                SourceRootPath: sourceRoot,
                ExportRootPath: string.Empty,
                ServerUrl: "https://example.test"));
            var annotationStore = new FakeClipAnnotationStore();
            await annotationStore.SaveAsync(
                sourceRoot,
                new ClipAnnotation("latest.mp4", "latest-clip", DateTimeOffset.UtcNow));

            var exportService = new RecordingClipExportService();
            using var monitor = new SourceRootChangeMonitor(settingsStore);
            var service = CreateWorkspaceService(
                settingsStore,
                new FileSystemClipBrowserService(),
                annotationStore,
                exportService,
                new FakeClipTrimService(),
                new FakeThumbnailService(),
                new PartialSha1HashService(),
                new FakeServerHashService(),
                monitor,
                new FakeClipTrashService());

            var state = await service.GetWorkspaceStateAsync(null);
            Assert.True(state.CanExportNamedClips);

            var result = await service.ExportNamedClipsAsync(forceLocalExport: false);
            Assert.Equal(1, result.ExportedCount);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                service.ExportNamedClipsAsync(forceLocalExport: true));
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteClipAsync_PreservesMetadataAndRestoresTitleAndTagsAfterRefresh(bool failMove)
    {
        var sourceRoot = CreateTempDirectory();
        try
        {
            var clipPath = Path.Combine(sourceRoot, "a clip.mp4");
            await File.WriteAllTextAsync(clipPath, "original video");
            var settingsStore = new FakeAppSettingsStore(new AppSettings(sourceRoot, sourceRoot, string.Empty));
            var annotations = new FakeClipAnnotationStore();
            var originalAnnotation = new ClipAnnotation("a clip.mp4", "named clip", DateTimeOffset.UtcNow, 36, 98);
            await annotations.SaveAsync(sourceRoot, originalAnnotation);
            await annotations.SaveAsync(sourceRoot,
                new ClipAnnotation("another missing clip.mp4", "other title", DateTimeOffset.UtcNow));
            var trash = new FakeClipTrashService { FailMove = failMove };
            using var monitor = new SourceRootChangeMonitor(settingsStore);
            var service = CreateWorkspaceService(settingsStore, new FileSystemClipBrowserService(),
                annotations, new RecordingClipExportService(), new FakeClipTrimService(),
                new FakeThumbnailService(), new PartialSha1HashService(), new FakeServerHashService(),
                monitor, trash);

            if (failMove)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => service.DeleteClipAsync("a clip.mp4"));
                Assert.Equal("original video", await File.ReadAllTextAsync(clipPath));
                Assert.Equal(originalAnnotation, (await annotations.LoadAsync(sourceRoot))["a clip.mp4"]);
            }
            else
            {
                await service.DeleteClipAsync("a clip.mp4");
                Assert.False(File.Exists(clipPath));
                Assert.Equal("original video", await File.ReadAllTextAsync(trash.TrashedPath!));
                var whileTrashed = await service.GetWorkspaceStateAsync(null);
                Assert.Empty(whileTrashed.Clips);
                Assert.Equal(0, whileTrashed.ReadyClipCount);
                Assert.False(whileTrashed.CanExportNamedClips);
                Assert.Equal(originalAnnotation, (await annotations.LoadAsync(sourceRoot))["a clip.mp4"]);
                Assert.Equal(2, (await annotations.LoadAsync(sourceRoot)).Count);

                // Recreate the service as on restart, then restore to the original path.
                service = CreateWorkspaceService(settingsStore, new FileSystemClipBrowserService(),
                    annotations, new RecordingClipExportService(), new FakeClipTrimService(),
                    new FakeThumbnailService(), new PartialSha1HashService(), new FakeServerHashService(),
                    monitor, trash);
                File.Move(trash.TrashedPath!, clipPath);
                var afterRestore = await service.GetWorkspaceStateAsync(null);
                var restored = Assert.Single(afterRestore.Clips);
                Assert.Equal("named clip", restored.AssignedName);
                Assert.Equal("named clip", restored.DisplayName);
                Assert.Equal(36, restored.UploaderTagId);
                Assert.Equal(98, restored.SubjectTagId);
                Assert.Equal(1, afterRestore.ReadyClipCount);
                Assert.True(afterRestore.CanExportNamedClips);

                await service.ClearAnnotationAsync("a clip.mp4");
                Assert.False((await annotations.LoadAsync(sourceRoot)).ContainsKey("a clip.mp4"));
            }
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
        }
    }

    [Fact]
    public async Task GetWorkspaceStateAsync_ClampsOutOfRangePageToLastAvailablePage()
    {
        var sourceRoot = CreateTempDirectory();
        try
        {
            for (var i = 0; i < 3; i++)
            {
                await File.WriteAllTextAsync(Path.Combine(sourceRoot, $"clip_{i}.mp4"), "video");
            }

            var settingsStore = new FakeAppSettingsStore(new AppSettings(sourceRoot, sourceRoot, string.Empty));
            using var monitor = new SourceRootChangeMonitor(settingsStore);
            var service = CreateWorkspaceService(
                settingsStore,
                new FileSystemClipBrowserService(),
                new FakeClipAnnotationStore(),
                new RecordingClipExportService(),
                new FakeClipTrimService(),
                new FakeThumbnailService(),
                new PartialSha1HashService(),
                new FakeServerHashService(),
                monitor,
                new FakeClipTrashService());

            var state = await service.GetWorkspaceStateAsync(ClipWorkspaceService.AllFoldersToken, page: 5, pageSize: 2);
            Assert.Equal(2, state.Page);
            Assert.Equal(2, state.PageSize);
            Assert.Equal(3, state.TotalClipsInFolder);
            Assert.Single(state.Clips);
        }
        finally
        {
            Directory.Delete(sourceRoot, recursive: true);
        }
    }

    [Fact]
    public async Task WorkspaceLearnsSubjectsFromThreeDistinctCorrectionsForTheSameGame()
    {
        var root = CreateTempDirectory();
        try
        {
            var source = Path.Combine(root, "clips");
            var directory = Directory.CreateDirectory(Path.Combine(source, "Discord")).FullName;
            var settingsStore = new FakeAppSettingsStore(new AppSettings(source, root, "https://example.test"));
            using var monitor = new SourceRootChangeMonitor(settingsStore);
            var appData = new AppDataPaths(Path.Combine(root, "settings"));
            var annotations = new FakeClipAnnotationStore();

            ClipWorkspaceService OpenWorkspace() => CreateWorkspaceService(settingsStore,
                new FileSystemClipBrowserService(), annotations, new RecordingClipExportService(),
                new FakeClipTrimService(), new FakeThumbnailService(), new PartialSha1HashService(),
                new FakeServerHashService(), monitor, new FakeClipTrashService(),
                new ClipSubjectLearningStore(appData, NullLogger<ClipSubjectLearningStore>.Instance));

            async Task CreateClip(string name, char game)
            {
                await File.WriteAllTextAsync(Path.Combine(directory, name), "test video");
                await File.WriteAllTextAsync(Path.Combine(directory, $".{name}.klipper-origin.json"),
                    JsonSerializer.Serialize(new { windowKey = new string(game, 64), clipId = Guid.NewGuid() }));
            }

            foreach (var name in new[] { "first.mp4", "second.mp4", "third.mp4", "next.mp4" })
            {
                await CreateClip(name, 'a');
            }
            await CreateClip("unrelated.mp4", 'b');

            var workspace = OpenWorkspace();
            await workspace.SaveAnnotationAsync(new SaveAnnotationRequest(
                "Discord/first.mp4", "First", SubjectTagId: 99, LearnSubject: true));
            await workspace.SaveAnnotationAsync(new SaveAnnotationRequest(
                "Discord/first.mp4", "Corrected first", SubjectTagId: 42, LearnSubject: true));
            await workspace.SaveAnnotationAsync(new SaveAnnotationRequest(
                "Discord/second.mp4", "Second", SubjectTagId: 42, LearnSubject: true));
            await workspace.SaveAnnotationAsync(new SaveAnnotationRequest(
                "Discord/third.mp4", "Third", SubjectTagId: 42));

            var before = await workspace.GetWorkspaceStateAsync(ClipWorkspaceService.AllFoldersToken);
            Assert.All(before.Clips, clip => Assert.Null(clip.SuggestedSubjectTagId));

            await workspace.SaveAnnotationAsync(new SaveAnnotationRequest(
                "Discord/third.mp4", "Third correction", SubjectTagId: 42, LearnSubject: true));

            var after = await OpenWorkspace().GetWorkspaceStateAsync(ClipWorkspaceService.AllFoldersToken);
            Assert.Equal(42, after.Clips.Single(clip => clip.FileName == "next.mp4").SuggestedSubjectTagId);
            Assert.Null(after.Clips.Single(clip => clip.FileName == "unrelated.mp4").SuggestedSubjectTagId);
            Assert.Equal(42, after.Clips.Single(clip => clip.FileName == "first.mp4").SubjectTagId);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeClipTrashService : IClipTrashService
    {
        public bool FailMove { get; init; }
        public string? TrashedPath { get; private set; }

        public Task MoveToTrashAsync(string fullPath, CancellationToken cancellationToken = default)
        {
            if (FailMove)
            {
                throw new InvalidOperationException("Trash is unavailable.");
            }

            TrashedPath = fullPath + ".trashed";
            File.Move(fullPath, TrashedPath);
            return Task.CompletedTask;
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

    private static ClipWorkspaceService CreateWorkspaceService(
        IAppSettingsStore settingsStore, IClipBrowserService browser, IClipAnnotationStore annotations,
        IClipExportService exporter, IClipTrimService trimmer, IClipThumbnailService thumbnails,
        IHashService hashes, IServerHashService server, SourceRootChangeMonitor monitor, IClipTrashService trash,
        ClipSubjectLearningStore? subjectLearning = null)
    {
        var catalog = new ClipCatalog(settingsStore, browser, annotations);
        return new ClipWorkspaceService(new WorkspaceQueryService(settingsStore, browser, catalog, monitor, subjectLearning),
            new ClipEditingService(settingsStore, annotations, trimmer, trash, hashes, thumbnails, catalog, monitor,
                subjectLearning: subjectLearning),
            new ClipExportWorkflow(settingsStore, browser, exporter, catalog, monitor),
            new ClipMetadataSyncService(settingsStore, browser, annotations, hashes, server, catalog, monitor),
            catalog, thumbnails);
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
