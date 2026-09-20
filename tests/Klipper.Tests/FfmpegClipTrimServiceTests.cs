using System.Diagnostics;
using Klipper.Core.Models;
using Klipper.Infrastructure.Media;

namespace Klipper.Tests;

public sealed class FfmpegClipTrimServiceTests
{
    [Fact]
    public async Task TrimAsync_RemovesStartEndAndMiddle_AndReplacesSource()
    {
        var directory = Path.Combine(Path.GetTempPath(), "klipper-trim-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "source.mp4");

        try
        {
            await RunAsync("ffmpeg", [
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=size=320x180:rate=30:duration=4",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", path
            ]);
            var originalLastWriteTimeUtc = new DateTime(2026, 9, 19, 19, 57, 20, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, originalLastWriteTimeUtc);
            var beforeSize = new FileInfo(path).Length;
            var clip = new ClipFile(
                directory, path, "source.mp4", string.Empty, "source.mp4", ".mp4",
                beforeSize, File.GetLastWriteTimeUtc(path));

            var result = await new FfmpegClipTrimService().TrimAsync(
                new ClipTrimRequest(clip, 0.5, 3.5, 1.5, 2.0));

            Assert.InRange(result.OriginalDurationSeconds, 3.9, 4.1);
            Assert.InRange(result.OutputDurationSeconds, 2.4, 2.6);
            Assert.True(File.Exists(path));
            Assert.True(new FileInfo(path).Length > 0);
            Assert.Equal(originalLastWriteTimeUtc, File.GetLastWriteTimeUtc(path));
            Assert.Empty(Directory.EnumerateFiles(directory, "*.klipper-trim-*"));

            var durationText = await RunAsync("ffprobe", [
                "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path
            ]);
            Assert.InRange(double.Parse(durationText.Trim(), System.Globalization.CultureInfo.InvariantCulture), 2.4, 2.7);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static async Task<string> RunAsync(string fileName, IReadOnlyList<string> arguments)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        Assert.True(process.ExitCode == 0, await error);
        return await output;
    }
}
