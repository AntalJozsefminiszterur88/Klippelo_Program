using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Hashing;
using Klipper.Infrastructure.Scanning;
using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class TrimUndoTests
{
    [Fact]
    public async Task Trim_KeepsOriginal_AndRevertRestoresIt()
    {
        using var world = new World();
        var clipPath = world.CreateClip("Game/clip.mp4", "original recording");
        var modified = File.GetLastWriteTimeUtc(clipPath);

        var trimmed = await world.Editing.TrimClipAsync(new TrimClipRequest("Game/clip.mp4", 1, 5));

        Assert.True(trimmed.CanRevert);
        Assert.Equal("trimmed", File.ReadAllText(clipPath));
        var entry = world.Store.Find(world.Root, "Game/clip.mp4");
        Assert.NotNull(entry);
        Assert.Equal(10, entry!.OriginalDurationSeconds);
        Assert.Equal("original recording", File.ReadAllText(world.Store.GetBackupPath(world.Root, entry)));

        // A mentések mappája nem jelenik meg sem klipként, sem mappaként.
        var state = await world.Queries.GetWorkspaceStateAsync(ClipWorkspaceService.AllFoldersToken);
        var listed = Assert.Single(state.Clips);
        Assert.Equal("Game/clip.mp4", listed.RelativePath);
        Assert.Equal(10, listed.TrimOriginalDurationSeconds);
        var rootState = await world.Queries.GetWorkspaceStateAsync(null);
        Assert.DoesNotContain(rootState.Folders, folder => folder.Name == TrimUndoStore.FolderName);

        var reverted = await world.Editing.RevertTrimAsync("Game/clip.mp4");

        Assert.Equal(10, reverted.RestoredDurationSeconds);
        Assert.Equal("original recording", File.ReadAllText(clipPath));
        Assert.Equal(modified, File.GetLastWriteTimeUtc(clipPath));
        Assert.Null(world.Store.Find(world.Root, "Game/clip.mp4"));
        // A vágott változat a kukába került, a mentések mappája pedig kiürült és eltűnt.
        var trashed = Assert.Single(world.Trash.Trashed);
        Assert.Equal("trimmed", File.ReadAllText(trashed));
        Assert.False(Directory.Exists(TrimUndoStore.GetFolderPath(world.Root)));

        var after = await world.Queries.GetWorkspaceStateAsync(ClipWorkspaceService.AllFoldersToken);
        Assert.Null(Assert.Single(after.Clips).TrimOriginalDurationSeconds);
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Editing.RevertTrimAsync("Game/clip.mp4"));
    }

    [Fact]
    public async Task SecondTrim_KeepsTheFirstOriginal()
    {
        using var world = new World();
        var clipPath = world.CreateClip("clip.mp4", "original recording");

        await world.Editing.TrimClipAsync(new TrimClipRequest("clip.mp4", 1, 5));
        await world.Editing.TrimClipAsync(new TrimClipRequest("clip.mp4", 0, 2));

        var backups = Directory.GetFiles(TrimUndoStore.GetFolderPath(world.Root), "*.mp4");
        Assert.Equal("original recording", File.ReadAllText(Assert.Single(backups)));

        await world.Editing.RevertTrimAsync("clip.mp4");
        Assert.Equal("original recording", File.ReadAllText(clipPath));
    }

    [Fact]
    public async Task RevertSurvivesRestart_AndRename()
    {
        using var world = new World();
        world.CreateClip("clip.mp4", "original recording");
        await world.Editing.TrimClipAsync(new TrimClipRequest("clip.mp4", 1, 5));

        var renamed = await world.Editing.RenameClipAsync(new RenameClipRequest("clip.mp4", "clutch"));
        Assert.Equal("clutch.mp4", renamed.NewRelativePath);

        // Új példány = a program újraindult: a lista a lemezről töltődik vissza.
        var restarted = world.Reopen();
        Assert.NotNull(restarted.Store.Find(world.Root, "clutch.mp4"));
        Assert.Null(restarted.Store.Find(world.Root, "clip.mp4"));

        await restarted.Editing.RevertTrimAsync("clutch.mp4");
        Assert.Equal("original recording", File.ReadAllText(Path.Combine(world.Root, "clutch.mp4")));
    }

    [Fact]
    public async Task DeletingTheClip_SendsItsOriginalToTheTrashToo()
    {
        using var world = new World();
        world.CreateClip("clip.mp4", "original recording");
        await world.Editing.TrimClipAsync(new TrimClipRequest("clip.mp4", 1, 5));

        await world.Editing.DeleteClipAsync("clip.mp4");

        Assert.Equal(2, world.Trash.Trashed.Count);
        Assert.Contains(world.Trash.Trashed, path => File.ReadAllText(path) == "original recording");
        Assert.False(Directory.Exists(TrimUndoStore.GetFolderPath(world.Root)));
    }

    [Fact]
    public async Task ExpiredOriginals_GoToTheTrash()
    {
        using var world = new World();
        world.CreateClip("clip.mp4", "original recording");
        await world.Editing.TrimClipAsync(new TrimClipRequest("clip.mp4", 1, 5));

        world.Clock.Now += TrimUndoStore.Retention - TimeSpan.FromHours(2);
        await world.Store.PruneAsync(world.Root);
        Assert.NotNull(world.Store.Find(world.Root, "clip.mp4"));

        world.Clock.Now += TimeSpan.FromHours(3);
        await world.Store.PruneAsync(world.Root);

        Assert.Null(world.Store.Find(world.Root, "clip.mp4"));
        Assert.Equal("original recording", File.ReadAllText(Assert.Single(world.Trash.Trashed)));
        await Assert.ThrowsAsync<InvalidOperationException>(() => world.Editing.RevertTrimAsync("clip.mp4"));
        // A vágott klip a helyén maradt.
        Assert.Equal("trimmed", File.ReadAllText(Path.Combine(world.Root, "clip.mp4")));
    }

    private sealed class World : IDisposable
    {
        private readonly FakeSettingsStore settings;
        private readonly FakeAnnotationStore annotations = new();
        private readonly SourceRootChangeMonitor monitor;
        private readonly string tempRoot;

        public World()
        {
            tempRoot = Path.Combine(Path.GetTempPath(), "klipper-tests", Guid.NewGuid().ToString("N"));
            Root = Directory.CreateDirectory(Path.Combine(tempRoot, "clips")).FullName;
            Trash = new FakeTrash(Directory.CreateDirectory(Path.Combine(tempRoot, "trash")).FullName);
            settings = new FakeSettingsStore(new AppSettings(Root, Path.Combine(tempRoot, "export"), string.Empty));
            monitor = new SourceRootChangeMonitor(settings);
            (Store, Editing, Queries) = Build();
        }

        public string Root { get; }
        public FakeTrash Trash { get; }
        public FakeClock Clock { get; } = new();
        public TrimUndoStore Store { get; }
        public ClipEditingService Editing { get; }
        public WorkspaceQueryService Queries { get; }

        public string CreateClip(string relativePath, string content)
        {
            var path = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, content);
            File.SetLastWriteTimeUtc(path, new DateTime(2026, 9, 19, 19, 57, 20, DateTimeKind.Utc));
            return path;
        }

        public (TrimUndoStore Store, ClipEditingService Editing, WorkspaceQueryService Queries) Reopen() => Build();

        private (TrimUndoStore, ClipEditingService, WorkspaceQueryService) Build()
        {
            var browser = new FileSystemClipBrowserService();
            var catalog = new ClipCatalog(settings, browser, annotations);
            var store = new TrimUndoStore(Trash, timeProvider: Clock);
            var editing = new ClipEditingService(settings, annotations, new KeepingTrimService(), Trash,
                new PartialSha1HashService(), new FakeThumbnails(), catalog, monitor, trimUndo: store);
            var queries = new WorkspaceQueryService(settings, browser, catalog, monitor, trimUndo: store);
            return (store, editing, queries);
        }

        public void Dispose()
        {
            monitor.Dispose();
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    // Úgy viselkedik, mint az igazi vágó: az eredetit a kért helyre teszi, a klip
    // helyére pedig a "vágott" tartalom kerül, az eredeti módosítási idővel.
    private sealed class KeepingTrimService : IClipTrimService
    {
        public Task<ClipTrimResult> TrimAsync(ClipTrimRequest request, CancellationToken cancellationToken = default)
        {
            var path = request.Clip.FullPath;
            var modified = File.GetLastWriteTimeUtc(path);
            if (request.KeepOriginalAtPath is { } keep)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(keep)!);
                File.Move(path, keep);
            }

            File.WriteAllText(path, "trimmed");
            File.SetLastWriteTimeUtc(path, modified);
            return Task.FromResult(new ClipTrimResult(10, 4, 7));
        }
    }

    private sealed class FakeTrash(string directory) : IClipTrashService
    {
        public List<string> Trashed { get; } = [];

        public Task MoveToTrashAsync(string fullPath, CancellationToken cancellationToken = default)
        {
            var target = Path.Combine(directory, $"{Trashed.Count}-{Path.GetFileName(fullPath)}");
            File.Move(fullPath, target);
            Trashed.Add(target);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 27, 12, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class FakeSettingsStore(AppSettings settings) : IAppSettingsStore
    {
        private AppSettings current = settings;
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(current);
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
        {
            current = settings;
            return Task.CompletedTask;
        }
    }

    private sealed class FakeAnnotationStore : IClipAnnotationStore
    {
        private readonly Dictionary<string, ClipAnnotation> annotations = new(StringComparer.OrdinalIgnoreCase);

        public Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadAsync(string rootPath, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<string, ClipAnnotation>>(
                new Dictionary<string, ClipAnnotation>(annotations, StringComparer.OrdinalIgnoreCase));

        public Task SaveAsync(string rootPath, ClipAnnotation annotation, CancellationToken cancellationToken = default)
        {
            annotations[annotation.ClipRelativePath] = annotation;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string rootPath, string clipRelativePath, CancellationToken cancellationToken = default)
        {
            annotations.Remove(clipRelativePath);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeThumbnails : IClipThumbnailService
    {
        public Task<string?> GetThumbnailPathAsync(ClipFile clip, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(null);
    }
}
