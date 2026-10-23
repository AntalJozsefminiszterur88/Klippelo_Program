using System.Diagnostics;
using System.Text.Json;
using Klipper.App.Services;

namespace Klipper.Tests;

public sealed class MpvPlaybackTests
{
    [Fact]
    public async Task CommandResponsesAndObservedPropertiesWorkWithoutAWindow()
    {
        var root = Path.Combine(Path.GetTempPath(), "klipper-mpv-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var endpoint = OperatingSystem.IsWindows() ? "klipper-test-" + Guid.NewGuid().ToString("N") : Path.Combine(root, "ipc.sock");
        var start = new ProcessStartInfo("mpv") { UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in new[] { "--no-config", "--idle=yes", "--vo=null", "--ao=null", "--terminal=no", "--msg-level=all=no", $"--input-ipc-server={endpoint}" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            using var connection = await MpvCommandConnection.ConnectAsync(endpoint, timeout.Token);
            await connection.SendAsync(["get_property", "idle-active"], timeout.Token);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                connection.SendAsync(["get_property", "klipper-nonexistent-property"], timeout.Token));
            var paused = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var observer = new MpvPlaybackObserver((name, data) =>
            {
                if (name == "pause" && data.ValueKind == JsonValueKind.True) paused.TrySetResult(true);
            });
            await observer.StartAsync(endpoint, timeout.Token);
            await connection.SendAsync(["set_property", "pause", true], timeout.Token);
            Assert.True(await paused.Task.WaitAsync(timeout.Token));
            await observer.StopAsync();
            await observer.StopAsync();
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
            await process.WaitForExitAsync();
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task WaitingForMissingIpcEndpointCanBeCancelled()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));
        var missing = OperatingSystem.IsWindows() ? "missing-" + Guid.NewGuid().ToString("N")
            : Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N") + ".sock");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MpvCommandConnection.ConnectAsync(missing, timeout.Token));
    }

    [Fact]
    public void LaunchOptionsKeepPlaylistFilesAsSeparateArguments()
    {
        var arguments = MpvLaunchOptions.BuildArguments(new IntPtr(123), "endpoint", ["first clip.mp4", "second clip.mp4"], 99, "input config.conf");
        Assert.Contains("--wid=123", arguments);
        Assert.Contains("--playlist-start=1", arguments);
        Assert.Contains("--input-conf=input config.conf", arguments);
        Assert.Equal(new[] { "first clip.mp4", "second clip.mp4" }, arguments.TakeLast(2));
    }
}
