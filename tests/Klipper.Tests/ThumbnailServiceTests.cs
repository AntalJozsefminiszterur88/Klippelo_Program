using Klipper.Core.Models;
using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Tests;

public sealed class ThumbnailServiceTests
{
    [Fact]
    public async Task ConcurrentRequestsShareACompleteImageAndInvalidationReplacesIt()
    {
        var root = Path.Combine(Path.GetTempPath(), "klipper-thumbnail-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var video = Path.Combine(root, "source.mp4");
        try
        {
            await CreateVideoAsync(video, "blue");
            var info = new FileInfo(video);
            var clip = new ClipFile(root, video, "source.mp4", "", "source.mp4", ".mp4", info.Length, info.LastWriteTimeUtc);
            var paths = new AppDataPaths(Path.Combine(root, "appdata"));
            var service = new FfmpegClipThumbnailService(paths);
            var images = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => service.GetThumbnailPathAsync(clip)));
            var image = Assert.Single(images.Distinct());
            Assert.NotNull(image);
            var before = await File.ReadAllBytesAsync(image!);
            Assert.NotEmpty(before);
            Assert.Single(Directory.GetFiles(paths.ThumbnailDirectoryPath));

            await CreateVideoAsync(video, "red");
            await service.InvalidateAsync(clip);
            Assert.False(File.Exists(image));
            // Even unchanged caller metadata cannot return the old cached image after invalidation.
            var replacement = await service.GetThumbnailPathAsync(clip);
            Assert.NotNull(replacement);
            Assert.False(before.SequenceEqual(await File.ReadAllBytesAsync(replacement!)));
            Assert.Single(Directory.GetFiles(paths.ThumbnailDirectoryPath));
        }
        finally { Directory.Delete(root, true); }
    }

    private static Task<string> CreateVideoAsync(string path, string color) => MediaProcessRunner.RunAsync("ffmpeg", [
        "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", $"color=c={color}:size=32x32:rate=2:duration=1",
        "-c:v", "mpeg4", "-threads", "1", "-y", path,
    ]);
}
