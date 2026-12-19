using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Tests;

public sealed class FfmpegResolverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"klipper-ffmpeg-resolver-{Guid.NewGuid():N}");

    [Fact]
    public void Resolve_PrefersManagedFfmpegDirectory()
    {
        var appData = new AppDataPaths(_root);
        var managedDir = MediaBinaryResolver.GetManagedFfmpegDirectory(appData);
        Directory.CreateDirectory(managedDir);

        var exeSuffix = OperatingSystem.IsWindows() ? ".exe" : string.Empty;
        var ffmpegPath = Path.Combine(managedDir, $"ffmpeg{exeSuffix}");
        var ffprobePath = Path.Combine(managedDir, $"ffprobe{exeSuffix}");
        File.WriteAllText(ffmpegPath, "stub");
        File.WriteAllText(ffprobePath, "stub");

        Assert.Equal(ffmpegPath, MediaBinaryResolver.Resolve("ffmpeg", appData));
        Assert.Equal(ffprobePath, MediaBinaryResolver.Resolve("ffprobe", appData));
        Assert.True(MediaBinaryResolver.AreFfmpegToolsAvailable(appData));
        Assert.Null(MediaBinaryResolver.Resolve("definitely-nonexistent-klipper-binary-xyz", appData));
        Assert.Equal("definitely-nonexistent-klipper-binary-xyz", MediaBinaryResolver.ResolveOrDefault("definitely-nonexistent-klipper-binary-xyz", appData));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
