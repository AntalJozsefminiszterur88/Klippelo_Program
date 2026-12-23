using System.Diagnostics;

namespace Klipper.Web.Api.Services;

public sealed class ObsProcessRestarter(ILogger<ObsProcessRestarter> logger)
{
    private readonly SemaphoreSlim restartGate = new(1, 1);

    public async Task<bool> IsObsRunningAsync(CancellationToken cancellationToken = default)
    {
        if (OperatingSystem.IsLinux())
        {
            var flatpak = await RunShortAsync("flatpak", ["ps", "--columns=application"], cancellationToken);
            if (flatpak.ExitCode == 0
                && flatpak.StdOut.Split('\n').Any(line => line.Trim().Equals("com.obsproject.Studio", StringComparison.Ordinal)))
            {
                return true;
            }

            var pgrep = await RunShortAsync("pgrep", ["-x", "obs"], cancellationToken);
            return pgrep.ExitCode == 0;
        }

        if (OperatingSystem.IsWindows())
        {
            return Process.GetProcessesByName("obs64").Length > 0
                || Process.GetProcessesByName("obs32").Length > 0;
        }

        return false;
    }

    public async Task<(bool Success, string Message)> RestartObsAsync(CancellationToken cancellationToken = default)
    {
        if (!await restartGate.WaitAsync(0, cancellationToken))
        {
            return (false, "Az OBS újraindítása már folyamatban van.");
        }

        try
        {
            if (OperatingSystem.IsLinux())
            {
                return await RestartLinuxAsync(cancellationToken);
            }

            if (OperatingSystem.IsWindows())
            {
                return await RestartWindowsAsync(cancellationToken);
            }

            return (false, "Az automatikus OBS újraindítás ezen a rendszeren nem támogatott.");
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Az OBS újraindítása sikertelen.");
            return (false, $"Az OBS újraindítása sikertelen: {error.Message}");
        }
        finally
        {
            restartGate.Release();
        }
    }

    private async Task<(bool Success, string Message)> RestartLinuxAsync(CancellationToken cancellationToken)
    {
        var flatpakPs = await RunShortAsync("flatpak", ["ps", "--columns=application"], cancellationToken);
        var isRunningFlatpak = flatpakPs.ExitCode == 0
            && flatpakPs.StdOut.Split('\n').Any(line => line.Trim().Equals("com.obsproject.Studio", StringComparison.Ordinal));
        var isFlatpakInstalled = isRunningFlatpak
            || (await RunShortAsync("flatpak", ["info", "com.obsproject.Studio"], cancellationToken)).ExitCode == 0;

        // 1. Gracefully terminate OBS
        await RunShortAsync("pkill", ["-TERM", "-x", "obs"], cancellationToken);
        for (var i = 0; i < 10; i++)
        {
            if (!await IsObsRunningAsync(cancellationToken))
            {
                break;
            }

            await Task.Delay(500, cancellationToken);
        }

        // 2. Force stop if still alive
        if (await IsObsRunningAsync(cancellationToken))
        {
            if (isRunningFlatpak)
            {
                await RunShortAsync("flatpak", ["kill", "com.obsproject.Studio"], cancellationToken);
            }

            await RunShortAsync("pkill", ["-KILL", "-x", "obs"], cancellationToken);
            for (var i = 0; i < 6; i++)
            {
                if (!await IsObsRunningAsync(cancellationToken))
                {
                    break;
                }

                await Task.Delay(500, cancellationToken);
            }
        }

        // 3. Remove sentinel files so OBS does not block on the crash-recovery dialog
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        CleanSentinelDirectory(Path.Combine(home, ".var", "app", "com.obsproject.Studio", "config", "obs-studio", ".sentinel"));
        CleanSentinelDirectory(Path.Combine(home, ".config", "obs-studio", ".sentinel"));

        await Task.Delay(1000, cancellationToken);

        // 4. Relaunch detached
        var customStartScript = Path.Combine(home, "Scripts", "start_obs_replay.sh");
        var launchArgs = File.Exists(customStartScript)
            ? new[] { "/bin/bash", customStartScript }
            : isFlatpakInstalled
                ? new[] { "flatpak", "run", "com.obsproject.Studio", "--disable-shutdown-check", "--startreplaybuffer", "--minimize-to-tray" }
                : new[] { "obs", "--disable-shutdown-check", "--startreplaybuffer", "--minimize-to-tray" };

        LaunchDetachedLinux(launchArgs);

        for (var i = 0; i < 24; i++)
        {
            await Task.Delay(500, cancellationToken);
            if (await IsObsRunningAsync(cancellationToken))
            {
                return (true, "Az OBS újraindult (Replay Buffer módban).");
            }
        }

        return (false, "Az OBS újraindítási parancs lefutott, de az OBS nem jelent meg 12 másodpercen belül.");
    }

    private async Task<(bool Success, string Message)> RestartWindowsAsync(CancellationToken cancellationToken)
    {
        string? exePath = null;
        var processes = Process.GetProcessesByName("obs64")
            .Concat(Process.GetProcessesByName("obs32"))
            .ToList();

        foreach (var proc in processes)
        {
            try
            {
                exePath ??= proc.MainModule?.FileName;
                if (!proc.CloseMainWindow())
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
        }

        await Task.Delay(2000, cancellationToken);
        foreach (var proc in processes)
        {
            try
            {
                if (!proc.HasExited)
                {
                    proc.WaitForExit(3000);
                }

                if (!proc.HasExited)
                {
                    proc.Kill(entireProcessTree: true);
                }
            }
            catch
            {
            }
            finally
            {
                proc.Dispose();
            }
        }

        if (string.IsNullOrWhiteSpace(exePath))
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            var candidate = Path.Combine(programFiles, "obs-studio", "bin", "64bit", "obs64.exe");
            if (File.Exists(candidate))
            {
                exePath = candidate;
            }
        }

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            return (false, "Nem található az OBS futtatható fájlja az újraindításhoz.");
        }

        var startInfo = new ProcessStartInfo(exePath)
        {
            WorkingDirectory = Path.GetDirectoryName(exePath) ?? string.Empty,
            UseShellExecute = true,
        };
        startInfo.ArgumentList.Add("--disable-shutdown-check");
        startInfo.ArgumentList.Add("--startreplaybuffer");
        startInfo.ArgumentList.Add("--minimize-to-tray");
        Process.Start(startInfo);

        return (true, "Az OBS újraindult (Replay Buffer módban).");
    }

    private static void CleanSentinelDirectory(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(path))
            {
                try
                {
                    File.Delete(file);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }
    }

    private static void LaunchDetachedLinux(string[] commandAndArgs)
    {
        var startInfo = new ProcessStartInfo("setsid")
        {
            UseShellExecute = false,
            RedirectStandardInput = false,
            RedirectStandardOutput = false,
            RedirectStandardError = false,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-f");
        foreach (var item in commandAndArgs)
        {
            startInfo.ArgumentList.Add(item);
        }

        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
        {
            startInfo.Environment["DISPLAY"] = ":0";
        }

        try
        {
            Process.Start(startInfo);
        }
        catch
        {
            var fallback = new ProcessStartInfo(commandAndArgs[0])
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            for (var i = 1; i < commandAndArgs.Length; i++)
            {
                fallback.ArgumentList.Add(commandAndArgs[i]);
            }

            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DISPLAY")))
            {
                fallback.Environment["DISPLAY"] = ":0";
            }

            Process.Start(fallback);
        }
    }

    internal static async Task<(int ExitCode, string StdOut, string StdErr)> RunShortAsync(
        string fileName,
        IReadOnlyList<string> args,
        CancellationToken cancellationToken,
        int timeoutMs = 5000)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            };
            startInfo.Environment["LC_ALL"] = "C";
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return (-1, string.Empty, string.Empty);
            }

            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(timeoutMs);

            var outTask = process.StandardOutput.ReadToEndAsync(timeoutCts.Token);
            var errTask = process.StandardError.ReadToEndAsync(timeoutCts.Token);
            await process.WaitForExitAsync(timeoutCts.Token);
            return (process.ExitCode, await outTask, await errTask);
        }
        catch
        {
            return (-1, string.Empty, string.Empty);
        }
    }
}
