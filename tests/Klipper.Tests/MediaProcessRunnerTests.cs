using Klipper.Infrastructure.Media;

namespace Klipper.Tests;

public sealed class MediaProcessRunnerTests
{
    [Fact]
    public async Task DrainsLargeProcessOutputAndKeepsItBounded()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var output = await MediaProcessRunner.RunAsync("ffmpeg", ["-hide_banner", "-h", "full"], timeout.Token);
        Assert.NotEmpty(output);
        Assert.True(output.Length <= 128 * 1024);
    }

    [Fact]
    public async Task CancellationKillsLongRunningProcess()
    {
        using var cancellation = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaProcessRunner.RunAsync("ffmpeg", [
            "-hide_banner", "-loglevel", "error", "-re", "-f", "lavfi", "-i", "color=size=16x16:rate=1", "-f", "null", "-"
        ], cancellation.Token));
    }
}
