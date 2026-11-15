using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.Utilities;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class ClipPreviewServiceTests
{
    [Fact]
    public async Task OpusPreview_PreservesVideoAndAudioTimingAndSource_AndSharesConcurrentRequests()
    {
        var root = CreateRoot();
        try
        {
            var source = Path.Combine(root, "obs replay.mp4");
            await CreateVideo(source, "libopus");
            var original = SHA256.HashData(await File.ReadAllBytesAsync(source));
            var paths = new AppDataPaths(Path.Combine(root, "appdata"));
            var service = new ClipPreviewService(paths);
            var previews = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => service.GetPreviewPathAsync(source)));
            var preview = Assert.Single(previews.Distinct());
            Assert.NotEqual(source, preview);
            Assert.Equal(original, SHA256.HashData(await File.ReadAllBytesAsync(source)));
            Assert.Single(Directory.GetFiles(Path.GetDirectoryName(preview)!));

            var codec = await MediaProcessRunner.RunAsync("ffprobe", [
                "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_name",
                "-of", "default=nw=1:nk=1", preview
            ]);
            Assert.Equal("aac", codec.Trim());
            // Packet hashes prove the H.264 picture was not re-encoded.
            Assert.Equal(await VideoHash(source), await VideoHash(preview));
            Assert.InRange(Math.Abs(await Duration(source) - await Duration(preview)), 0, 0.03);

            // The signal is a pulse at 1.5 s. Check its position after decoding
            // from the start AND after a non-keyframe seek; don't reset each
            // track's timestamps independently (that would lose the audio offset).
            var sourcePulse = await PulseTime(source, 0, root);
            Assert.InRange(sourcePulse, 1.46, 1.54);
            Assert.InRange(Math.Abs(sourcePulse - await PulseTime(preview, 0, root)), 0, 0.03);
            Assert.InRange(Math.Abs(sourcePulse - await PulseTime(preview, 1.1, root)), 0, 0.03);

            var modified = File.GetLastWriteTimeUtc(source).AddSeconds(1);
            File.SetLastWriteTimeUtc(source, modified);
            Assert.NotEqual(preview, await service.GetPreviewPathAsync(source));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("aac")]
    [InlineData(null)]
    public async Task CompatibleOrSilentClip_UsesOriginal(string? audioCodec)
    {
        var root = CreateRoot();
        try
        {
            var source = Path.Combine(root, "source.mp4");
            await CreateVideo(source, audioCodec);
            var service = new ClipPreviewService(new AppDataPaths(Path.Combine(root, "appdata")));
            Assert.Equal(source, await service.GetPreviewPathAsync(source));
            Assert.False(Directory.Exists(Path.Combine(root, "appdata", "previews-v1")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CancelledRequest_DoesNotLeavePartialPreview()
    {
        var root = CreateRoot();
        try
        {
            var source = Path.Combine(root, "source.mp4");
            await CreateVideo(source, "libopus");
            var service = new ClipPreviewService(new AppDataPaths(Path.Combine(root, "appdata")));
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.GetPreviewPathAsync(source, cancellation.Token));
            Assert.False(Directory.Exists(Path.Combine(root, "appdata", "previews-v1")));
        }
        finally { Directory.Delete(root, true); }
    }

    private static string CreateRoot()
    {
        var root = Path.Combine(Path.GetTempPath(), "klipper-preview-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static Task<string> CreateVideo(string path, string? audioCodec)
    {
        var args = new List<string> {
            "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-f", "lavfi", "-i",
            "testsrc2=size=160x90:rate=30:duration=3"
        };
        if (audioCodec != null)
            args.AddRange(["-itsoffset", "0.25", "-f", "lavfi", "-i",
                "aevalsrc=if(between(t\\,1.25\\,1.27)\\,0.8*sin(2*PI*1000*t)\\,0):s=48000:d=2.75"]);
        args.AddRange(["-c:v", "libx264", "-threads", "1", "-g", "60", "-pix_fmt", "yuv420p"]);
        if (audioCodec != null) args.AddRange(["-c:a", audioCodec]);
        args.Add(path);
        return MediaProcessRunner.RunAsync("ffmpeg", args);
    }

    private static Task<string> VideoHash(string path) => MediaProcessRunner.RunAsync("ffmpeg", [
        "-v", "error", "-i", path, "-map", "0:v:0", "-c", "copy", "-f", "hash", "-hash", "sha256", "-"
    ]);

    private static async Task<double> Duration(string path)
    {
        var text = await MediaProcessRunner.RunAsync("ffprobe", [
            "-v", "error", "-show_entries", "format=duration", "-of", "json", path
        ]);
        using var doc = JsonDocument.Parse(text);
        return double.Parse(doc.RootElement.GetProperty("format").GetProperty("duration").GetString()!, CultureInfo.InvariantCulture);
    }

    private static async Task<double> PulseTime(string path, double seek, string root)
    {
        var pcm = Path.Combine(root, Guid.NewGuid() + ".pcm");
        await MediaProcessRunner.RunAsync("ffmpeg", [
            "-v", "error", "-ss", seek.ToString(CultureInfo.InvariantCulture), "-i", path,
            "-vn", "-af", "aresample=async=1:first_pts=0", "-ac", "1", "-ar", "48000", "-f", "s16le", pcm
        ]);
        var bytes = await File.ReadAllBytesAsync(pcm);
        File.Delete(pcm);
        for (var i = 0; i < bytes.Length / 2; i++)
            if (Math.Abs((int)BitConverter.ToInt16(bytes, i * 2)) > 10000) return seek + i / 48000.0;
        throw new InvalidOperationException("Audio pulse missing");
    }
}
