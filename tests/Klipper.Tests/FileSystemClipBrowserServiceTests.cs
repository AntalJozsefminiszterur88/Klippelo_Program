using Klipper.Infrastructure.Scanning;

namespace Klipper.Tests;

public sealed class FileSystemClipBrowserServiceTests
{
    [Fact]
    public async Task GetDirectorySnapshotAsync_ReturnsImmediateFoldersAndMp4Files()
    {
        var rootPath = CreateTempDirectory();

        try
        {
            Directory.CreateDirectory(Path.Combine(rootPath, "match-01"));
            await File.WriteAllTextAsync(Path.Combine(rootPath, "root-clip.mp4"), "video");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "ignore.txt"), "text");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "match-01", "round-win.mp4"), "video");

            var service = new FileSystemClipBrowserService();
            var snapshot = await service.GetDirectorySnapshotAsync(rootPath);
            var allClips = await service.GetAllClipsAsync(rootPath);

            Assert.Single(snapshot.Folders);
            Assert.Equal("match-01", snapshot.Folders[0].Name);
            Assert.Single(snapshot.Clips);
            Assert.Equal("root-clip.mp4", snapshot.Clips[0].FileName);
            Assert.Equal(2, allClips.Count);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task GetDirectorySnapshotAsync_FindsObsFormatsCaseInsensitive()
    {
        var rootPath = CreateTempDirectory();

        try
        {
            await File.WriteAllTextAsync(Path.Combine(rootPath, "Replay_001.MP4"), "video");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "Replay_002.mkv"), "video");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "Replay_003.webm"), "video");

            var service = new FileSystemClipBrowserService();
            var snapshot = await service.GetDirectorySnapshotAsync(rootPath);

            Assert.Equal(3, snapshot.Clips.Count);
            Assert.Contains(snapshot.Clips, clip => clip.FileName == "Replay_001.MP4");
            Assert.Contains(snapshot.Clips, clip => clip.FileName == "Replay_002.mkv");
            Assert.Contains(snapshot.Clips, clip => clip.FileName == "Replay_003.webm");
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    [Fact]
    public async Task GetDirectorySnapshotAsync_RejectsNavigationOutsideRoot()
    {
        var rootPath = CreateTempDirectory();
        var outsidePath = CreateTempDirectory();

        try
        {
            var service = new FileSystemClipBrowserService();

            await Assert.ThrowsAsync<InvalidOperationException>(
                () => service.GetDirectorySnapshotAsync(rootPath, outsidePath));
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
            Directory.Delete(outsidePath, recursive: true);
        }
    }

    [Fact]
    public async Task GetAllClipsAsync_ExcludesInternalKlipperFolders()
    {
        var rootPath = CreateTempDirectory();

        try
        {
            Directory.CreateDirectory(Path.Combine(rootPath, "Valorant"));
            Directory.CreateDirectory(Path.Combine(rootPath, ".klipper-incoming"));
            Directory.CreateDirectory(Path.Combine(rootPath, "Valorant", ".klipper-trim-backup"));

            await File.WriteAllTextAsync(Path.Combine(rootPath, "Valorant", "ace.mp4"), "video");
            await File.WriteAllTextAsync(Path.Combine(rootPath, ".klipper-incoming", "temp.mp4"), "video");
            await File.WriteAllTextAsync(Path.Combine(rootPath, "Valorant", ".klipper-trim-backup", "orig.mp4"), "video");

            var service = new FileSystemClipBrowserService();
            var allClips = await service.GetAllClipsAsync(rootPath);

            Assert.Single(allClips);
            Assert.Equal("ace.mp4", allClips[0].FileName);
        }
        finally
        {
            Directory.Delete(rootPath, recursive: true);
        }
    }

    private static string CreateTempDirectory()
    {
        var path = Path.Combine(Path.GetTempPath(), "klipper-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }
}
