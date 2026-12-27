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

    [Fact]
    public async Task TrimAsync_WithKeepOriginalAtPath_MovesTheUntouchedOriginalThere()
    {
        var directory = Path.Combine(Path.GetTempPath(), "klipper-trim-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "source.mp4");
        var keepPath = Path.Combine(directory, ".klipper-trim-undo", "source (eredeti).mp4");

        try
        {
            await RunAsync("ffmpeg", [
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=size=320x180:rate=30:duration=4",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", path
            ]);
            var originalBytes = await File.ReadAllBytesAsync(path);
            var originalLastWriteTimeUtc = new DateTime(2026, 9, 19, 19, 57, 20, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(path, originalLastWriteTimeUtc);
            var clip = new ClipFile(
                directory, path, "source.mp4", string.Empty, "source.mp4", ".mp4",
                originalBytes.Length, File.GetLastWriteTimeUtc(path));

            // A lejátszó még nyitva tarthatja a fájlt egy pillanatig: a vágó megvárja.
            var playerHandle = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var release = Task.Run(async () =>
            {
                await Task.Delay(1500);
                playerHandle.Dispose();
            });

            var result = await new FfmpegClipTrimService().TrimAsync(
                new ClipTrimRequest(clip, 1.0, 3.0, KeepOriginalAtPath: keepPath));
            await release;

            Assert.InRange(result.OutputDurationSeconds, 1.9, 2.1);
            Assert.Equal(originalBytes, await File.ReadAllBytesAsync(keepPath));
            Assert.Equal(originalLastWriteTimeUtc, File.GetLastWriteTimeUtc(keepPath));
            Assert.Equal(originalLastWriteTimeUtc, File.GetLastWriteTimeUtc(path));
            var durationText = await RunAsync("ffprobe", [
                "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", path
            ]);
            Assert.InRange(double.Parse(durationText.Trim(), System.Globalization.CultureInfo.InvariantCulture), 1.9, 2.2);
            Assert.Empty(Directory.EnumerateFiles(directory, "*.klipper-trim-*"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task TrimAsync_SimpleTrim_AndMultiTrackMiddleCut_PreserveAllAudioTracksAndDuration()
    {
        var directory = Path.Combine(Path.GetTempPath(), "klipper-trim-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var simplePath = Path.Combine(directory, "simple.mp4");
        var multiTrackPath = Path.Combine(directory, "multi.mp4");

        try
        {
            await RunAsync("ffmpeg", [
                "-hide_banner", "-loglevel", "error", "-y",
                "-f", "lavfi", "-i", "testsrc=size=320x180:rate=30:duration=4",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=4",
                "-f", "lavfi", "-i", "sine=frequency=880:duration=4",
                "-map", "0:v", "-map", "1:a", "-map", "2:a",
                "-c:v", "libx264", "-pix_fmt", "yuv420p", "-c:a", "aac", multiTrackPath
            ]);
            File.Copy(multiTrackPath, simplePath);

            var simpleClip = new ClipFile(
                directory, simplePath, "simple.mp4", string.Empty, "simple.mp4", ".mp4",
                new FileInfo(simplePath).Length, File.GetLastWriteTimeUtc(simplePath));
            var simpleResult = await new FfmpegClipTrimService().TrimAsync(
                new ClipTrimRequest(simpleClip, 0.5, 3.0));
            Assert.InRange(simpleResult.OutputDurationSeconds, 2.4, 2.6);

            var simpleDuration = await RunAsync("ffprobe", [
                "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", simplePath
            ]);
            Assert.InRange(double.Parse(simpleDuration.Trim(), System.Globalization.CultureInfo.InvariantCulture), 2.4, 2.7);

            var multiClip = new ClipFile(
                directory, multiTrackPath, "multi.mp4", string.Empty, "multi.mp4", ".mp4",
                new FileInfo(multiTrackPath).Length, File.GetLastWriteTimeUtc(multiTrackPath));
            var multiResult = await new FfmpegClipTrimService().TrimAsync(
                new ClipTrimRequest(multiClip, 0.5, 3.5, 1.5, 2.0));
            Assert.InRange(multiResult.OutputDurationSeconds, 2.4, 2.6);

            var audioStreams = await RunAsync("ffprobe", [
                "-v", "error", "-select_streams", "a", "-show_entries", "stream=index", "-of", "csv=p=0", multiTrackPath
            ]);
            Assert.Equal(2, audioStreams.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length);

            var multiDuration = await RunAsync("ffprobe", [
                "-v", "error", "-show_entries", "format=duration", "-of", "default=nw=1:nk=1", multiTrackPath
            ]);
            Assert.InRange(double.Parse(multiDuration.Trim(), System.Globalization.CultureInfo.InvariantCulture), 2.4, 2.7);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void BuildArguments_UsesMultiCoreThreads_AndFastDualInputSeekForMiddleCut()
    {
        var clip = new ClipFile("/tmp", "/tmp/sample.mp4", "sample.mp4", string.Empty, "sample.mp4", ".mp4", 1024, DateTimeOffset.UtcNow);

        var simpleArgs = FfmpegClipTrimService.BuildArguments(
            new ClipTrimRequest(clip, 1.0, 5.0), audioTrackCount: 2, tempPath: "/tmp/out.tmp", processorCount: 16);
        Assert.Equal(["-threads", "16"], simpleArgs.SkipWhile(a => a != "-threads").Take(2).ToArray());
        Assert.Contains("-c:v", simpleArgs);
        var encoderIdx = simpleArgs.ToList().IndexOf("-c:v");
        Assert.Equal("libx264", simpleArgs[encoderIdx + 1]);
        Assert.Equal("-threads", simpleArgs[encoderIdx + 2]);
        Assert.Equal("16", simpleArgs[encoderIdx + 3]);

        var middleArgs = FfmpegClipTrimService.BuildArguments(
            new ClipTrimRequest(clip, 1.0, 8.0, 3.0, 5.0), audioTrackCount: 2, tempPath: "/tmp/out.tmp", processorCount: 16);
        var middleList = middleArgs.ToList();
        var filterThreadsIdx = middleList.IndexOf("-filter_complex_threads");
        Assert.True(filterThreadsIdx >= 0);
        Assert.Equal("16", middleList[filterThreadsIdx + 1]);

        Assert.Equal(2, middleList.Count(a => a == "-i"));
        var firstInputIdx = middleList.IndexOf("-i");
        var firstSeekIdx = middleList.IndexOf("-ss");
        Assert.True(firstSeekIdx >= 0 && firstSeekIdx < firstInputIdx);
        Assert.Equal(["-threads", "8"], middleList.Skip(firstSeekIdx - 2).Take(2).ToArray());
        var filterComplexIdx = middleList.IndexOf("-filter_complex");
        Assert.True(filterComplexIdx >= 0);
        var filterComplex = middleList[filterComplexIdx + 1];
        Assert.Contains("[a0_1]", filterComplex);
        Assert.Contains("[a1_1]", filterComplex);
        Assert.Contains("-map", middleArgs);
        Assert.Contains("[a1]", middleArgs);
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
