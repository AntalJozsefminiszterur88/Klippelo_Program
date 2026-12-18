using System.Diagnostics;
using System.Text.Json;

namespace Klipper.App.Services;

internal sealed class MpvPlayerSession : IDisposable
{
    private readonly string mpvExecutablePath;
    private readonly MpvPlaybackObserver observer;
    private Process? mpvProcess;
    private string? ipcEndpoint;
    private string? inputConfigPath;
    private MpvCommandConnection? connection;

    public MpvPlayerSession(string executablePath, Action<string?, JsonElement> onPropertyChanged)
    {
        mpvExecutablePath = executablePath;
        observer = new MpvPlaybackObserver(onPropertyChanged);
    }

    public Task SendAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false) =>
        connection?.SendAsync(command, cancellationToken, isAsync)
        ?? Task.FromException(new InvalidOperationException("Az mpv IPC nincs inicializálva vagy a kapcsolat megszűnt."));

    public async Task EnsureStartedAsync(IntPtr hostHandle, IReadOnlyList<string> pendingPlaylist,
        int pendingPlaylistIndex, CancellationToken cancellationToken)
    {
        if (mpvProcess is { HasExited: false })
        {
            return;
        }

        ipcEndpoint = MpvLaunchOptions.BuildIpcEndpoint();
        inputConfigPath = MpvLaunchOptions.CreateInputConfigFile();
        var arguments = MpvLaunchOptions.BuildArguments(hostHandle, ipcEndpoint, pendingPlaylist, pendingPlaylistIndex, inputConfigPath);

        var startInfo = new ProcessStartInfo
        {
            FileName = mpvExecutablePath,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        mpvProcess = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Nem sikerült elindítani az mpv preview folyamatot.");

        _ = Task.Run(async () =>
        {
            try
            {
                var outStr = await mpvProcess.StandardOutput.ReadToEndAsync();
                System.IO.File.AppendAllText("/tmp/mpv_out.log", outStr);
            }
            catch {}
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var errStr = await mpvProcess.StandardError.ReadToEndAsync();
                System.IO.File.AppendAllText("/tmp/mpv_err.log", errStr);
            }
            catch {}
        });

        try
        {
            connection = await MpvCommandConnection.ConnectAsync(ipcEndpoint, cancellationToken);
            await observer.StartAsync(ipcEndpoint, cancellationToken);
        }
        catch
        {
            await StopAsync(CancellationToken.None);
            throw;
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await observer.StopAsync();

        try
        {
            if (mpvProcess is { HasExited: false } && !string.IsNullOrWhiteSpace(ipcEndpoint))
            {
                if (connection is not null) await connection.TrySendAsync(new object[] { "quit" }, cancellationToken);
            }
        }
        catch
        {
        }

        connection?.Dispose();
        connection = null;

        if (mpvProcess is null)
        {
            CleanupIpcEndpoint();
            CleanupInputConfig();
            return;
        }

        try
        {
            if (!mpvProcess.HasExited)
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
                try
                {
                    await mpvProcess.WaitForExitAsync(timeout.Token);
                }
                catch (OperationCanceledException)
                {
                    mpvProcess.Kill(entireProcessTree: true);
                    await mpvProcess.WaitForExitAsync(cancellationToken);
                }
            }
        }
        finally
        {
            mpvProcess.Dispose();
            mpvProcess = null;
            CleanupIpcEndpoint();
            CleanupInputConfig();
        }
    }

    private void CleanupInputConfig()
    {
        var configPath = inputConfigPath;
        inputConfigPath = null;

        if (string.IsNullOrWhiteSpace(configPath))
        {
            return;
        }

        try
        {
            if (File.Exists(configPath))
            {
                File.Delete(configPath);
            }
        }
        catch
        {
        }
    }

    private void CleanupIpcEndpoint()
    {
        CleanupIpcEndpoint(ipcEndpoint);
        ipcEndpoint = null;
    }

    private static void CleanupIpcEndpoint(string? endpoint)
    {
        if (!OperatingSystem.IsWindows()
            && !string.IsNullOrWhiteSpace(endpoint)
            && File.Exists(endpoint))
        {
            try
            {
                File.Delete(endpoint);
            }
            catch
            {
            }
        }
    }

    public void Dispose()
    {
        observer.Dispose();
        connection?.Dispose();
        connection = null;
        var process = Interlocked.Exchange(ref mpvProcess, null);
        var endpoint = ipcEndpoint;
        ipcEndpoint = null;

        if (process is not null)
        {
            try
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
            finally
            {
                try
                {
                    process.Dispose();
                }
                catch
                {
                }
            }
        }

        CleanupIpcEndpoint(endpoint);
        CleanupInputConfig();
    }
}
