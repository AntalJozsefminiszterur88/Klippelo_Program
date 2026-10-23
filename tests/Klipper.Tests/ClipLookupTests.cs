using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Scanning;
using Klipper.Infrastructure.Settings;
using Klipper.Infrastructure.Utilities;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class ClipLookupTests : IDisposable
{
    private readonly string directory = Path.Combine(Path.GetTempPath(), "klipper-lookup-tests", Guid.NewGuid().ToString("N"));
    public ClipLookupTests() => Directory.CreateDirectory(directory);
    public void Dispose() => Directory.Delete(directory, true);

    [Fact]
    public async Task CatalogResolvesOneClipWithoutEnumeratingLibrary()
    {
        var paths = new AppDataPaths(Path.Combine(directory, "appdata"));
        var store = new JsonAppSettingsStore(paths);
        await store.SaveAsync(new AppSettings(directory, directory, ""));
        await File.WriteAllTextAsync(Path.Combine(directory, "clip.mp4"), "video");
        var catalog = new ClipCatalog(store, new SingleClipBrowser(), new JsonClipAnnotationStore(paths));
        Assert.Equal("clip.mp4", (await catalog.ResolveClipAsync("clip.mp4", default)).RelativePath);
    }

    [Theory]
    [InlineData("../outside.mp4")]
    [InlineData("folder/../../outside.mp4")]
    public async Task DirectLookupRejectsPathTraversal(string relativePath)
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new FileSystemClipBrowserService().GetClipAsync(directory, relativePath));
    }

    [Fact]
    public async Task LookupRejectsSymlinkEscapeButSupportsSymlinkRoot()
    {
        var clips = Path.Combine(directory, "clips");
        Directory.CreateDirectory(clips);
        await File.WriteAllTextAsync(Path.Combine(directory, "outside.mp4"), "outside");
        await File.WriteAllTextAsync(Path.Combine(clips, "inside.mp4"), "inside");
        File.CreateSymbolicLink(Path.Combine(clips, "escape.mp4"), Path.Combine(directory, "outside.mp4"));
        var alias = Path.Combine(directory, "alias");
        Directory.CreateSymbolicLink(alias, clips);
        var browser = new FileSystemClipBrowserService();
        await Assert.ThrowsAsync<InvalidOperationException>(() => browser.GetClipAsync(clips, "escape.mp4"));
        var clip = await browser.GetClipAsync(alias, "inside.mp4");
        Assert.Equal("inside.mp4", clip.RelativePath);
        Assert.Equal("", clip.DirectoryRelativePath);
    }

    [Fact]
    public async Task ContentChangeMarkerInvalidatesEvenEqualFileSizeAndDate()
    {
        var path = Path.Combine(directory, "clip.mp4");
        await File.WriteAllTextAsync(path, "before");
        var browser = new FileSystemClipBrowserService();
        var before = await browser.GetClipAsync(directory, "clip.mp4");
        var settings = new JsonAppSettingsStore(new AppDataPaths(Path.Combine(directory, "appdata")));
        using var monitor = new SourceRootChangeMonitor(settings);
        var oldVersion = monitor.GetContentVersion(before);
        await Task.Delay(20);
        var replacement = Path.Combine(directory, "replacement.tmp");
        await File.WriteAllTextAsync(replacement, "after!");
        File.SetLastWriteTimeUtc(replacement, before.ModifiedAtUtc.UtcDateTime);
        File.Move(replacement, path, true);
        var after = await browser.GetClipAsync(directory, "clip.mp4");
        monitor.MarkContentChanged(after.FullPath);
        Assert.Equal(before.ModifiedAtUtc, after.ModifiedAtUtc);
        Assert.Equal(before.SizeBytes, after.SizeBytes);
        Assert.NotEqual(oldVersion, monitor.GetContentVersion(after));
    }

    private sealed class SingleClipBrowser : IClipBrowserService
    {
        public Task<ClipFile> GetClipAsync(string rootPath, string relativePath, CancellationToken cancellationToken = default) =>
            new FileSystemClipBrowserService().GetClipAsync(rootPath, relativePath, cancellationToken);
        public Task<IReadOnlyList<ClipFile>> GetAllClipsAsync(string rootPath, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("Full scan must not be used to resolve a single clip.");
        public Task<ClipDirectorySnapshot> GetDirectorySnapshotAsync(string rootPath, string? currentPath = null,
            CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
