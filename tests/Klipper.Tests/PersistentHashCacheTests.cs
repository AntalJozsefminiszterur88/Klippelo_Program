using System.Security.Cryptography;
using Klipper.Infrastructure.Hashing;

namespace Klipper.Tests;

public sealed class PersistentHashCacheTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-hash-tests", Guid.NewGuid().ToString("N"));
    public PersistentHashCacheTests() => Directory.CreateDirectory(root);
    public void Dispose() => Directory.Delete(root, true);

    [Fact]
    public async Task RestartReusesHashWithoutOpeningVideo()
    {
        var path = Path.Combine(root, "source.mp4");
        var cache = Path.Combine(root, "cache");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var expected = await new PartialSha1HashService(cache).ComputeHashAsync(path);
        // A new service has no memory cache; an exclusive lock prevents rereading the video.
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None);
        Assert.Equal(expected, await new PartialSha1HashService(cache).ComputeHashAsync(path));
    }

    [Fact]
    public async Task RestartInvalidatesChangedFileAndRecoversFromBrokenCache()
    {
        var path = Path.Combine(root, "source.mp4");
        var cache = Path.Combine(root, "cache");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var original = await new PartialSha1HashService(cache).ComputeHashAsync(path);
        await File.WriteAllBytesAsync(path, [3, 2, 1]);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddSeconds(2));
        var expected = Convert.ToHexString(SHA1.HashData(new byte[] { 3, 2, 1 })).ToLowerInvariant();
        Assert.NotEqual(original, expected);
        Assert.Equal(expected, await new PartialSha1HashService(cache).ComputeHashAsync(path));
        await File.WriteAllTextAsync(Assert.Single(Directory.GetFiles(cache)), "broken JSON");
        Assert.Equal(expected, await new PartialSha1HashService(cache).ComputeHashAsync(path));
        File.Delete(path);
        Assert.Null(await new PartialSha1HashService(cache).ComputeHashAsync(path));
    }

    [Fact]
    public async Task ExplicitInvalidationRehashesChangedContentEvenWithSameSizeAndTimestamp()
    {
        var path = Path.Combine(root, "source.mp4");
        var cache = Path.Combine(root, "cache");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        var service = new PartialSha1HashService(cache);
        var before = await service.ComputeHashAsync(path);
        var modified = File.GetLastWriteTimeUtc(path);
        await File.WriteAllBytesAsync(path, [3, 2, 1]);
        File.SetLastWriteTimeUtc(path, modified);
        await service.InvalidateAsync(path);
        var expected = Convert.ToHexString(SHA1.HashData(new byte[] { 3, 2, 1 })).ToLowerInvariant();
        Assert.NotEqual(before, expected);
        Assert.Equal(expected, await new PartialSha1HashService(cache).ComputeHashAsync(path));
        Assert.Equal(expected, await service.ComputeHashAsync(path));
    }

    [Fact]
    public async Task UnwritableCacheDoesNotPreventHashing()
    {
        var path = Path.Combine(root, "source.mp4");
        var cache = Path.Combine(root, "file-instead-of-directory");
        await File.WriteAllBytesAsync(path, [1, 2, 3]);
        await File.WriteAllTextAsync(cache, "occupied");
        Assert.NotNull(await new PartialSha1HashService(cache).ComputeHashAsync(path));
    }
}
