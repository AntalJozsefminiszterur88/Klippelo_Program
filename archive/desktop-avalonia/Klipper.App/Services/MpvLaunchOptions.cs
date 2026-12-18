using System.Globalization;

namespace Klipper.App.Services;

internal static class MpvLaunchOptions
{
    public static bool IsSupportedPlatform()
    {
        return OperatingSystem.IsWindows() || OperatingSystem.IsLinux();
    }

    public static string? ResolveMpvExecutable()
    {
        if (OperatingSystem.IsWindows())
        {
            var candidates = new[]
            {
                Path.Combine(AppContext.BaseDirectory, "mpv.exe"),
                Path.Combine(AppContext.BaseDirectory, "mpv", "mpv.exe"),
                "mpv.exe",
                "mpv"
            };

            return candidates.FirstOrDefault(ExecutableExists);
        }

        var linuxCandidates = new[]
        {
            "/usr/bin/mpv",
            "/usr/local/bin/mpv",
            "mpv"
        };

        return linuxCandidates.FirstOrDefault(ExecutableExists);
    }

    public static bool ExecutableExists(string candidate)
    {
        if (Path.IsPathRooted(candidate))
        {
            return File.Exists(candidate);
        }

        var path = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        var executableExtensions = OperatingSystem.IsWindows()
            ? new[] { string.Empty, ".exe", ".cmd", ".bat" }
            : new[] { string.Empty };

        foreach (var directory in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var extension in executableExtensions)
            {
                var probe = Path.Combine(directory, candidate.EndsWith(extension, StringComparison.OrdinalIgnoreCase)
                    ? candidate
                    : $"{candidate}{extension}");

                if (File.Exists(probe))
                {
                    return true;
                }
            }
        }

        return false;
    }

    public static bool HostDescriptorIsSupported(string? descriptor)
    {
        if (string.IsNullOrWhiteSpace(descriptor))
        {
            return false;
        }

        if (OperatingSystem.IsWindows())
        {
            return string.Equals(descriptor, "HWND", StringComparison.OrdinalIgnoreCase);
        }

        return string.Equals(descriptor, "X11", StringComparison.OrdinalIgnoreCase)
            || string.Equals(descriptor, "XID", StringComparison.OrdinalIgnoreCase);
    }

    public static string BuildIpcEndpoint()
    {
        if (OperatingSystem.IsWindows())
        {
            return $"klipper-mpv-{Guid.NewGuid():N}";
        }

        return Path.Combine(Path.GetTempPath(), $"klipper-mpv-{Guid.NewGuid():N}.sock");
    }

    public static IReadOnlyList<string> BuildArguments(
        IntPtr handle,
        string endpoint,
        IReadOnlyList<string> playlist,
        int startIndex,
        string? inputConfigPath)
    {
        var wid = OperatingSystem.IsWindows()
            ? unchecked((uint)handle.ToInt64()).ToString(CultureInfo.InvariantCulture)
            : handle.ToInt64().ToString(CultureInfo.InvariantCulture);

        var arguments = new List<string>
        {
            "--no-config",
            "--idle=yes",
            "--force-window=immediate",
            "--keep-open=no",
            "--no-border",
            "--no-title-bar",
            "--terminal=no",
            "--no-input-default-bindings",
            "--input-cursor=yes",
            "--input-vo-keyboard=yes",
            "--osc=no",
            "--audio-display=no",
            "--msg-level=all=no",
            $"--wid={wid}",
            $"--input-ipc-server={endpoint}"
        };

        if (!string.IsNullOrWhiteSpace(inputConfigPath))
        {
            arguments.Add($"--input-conf={inputConfigPath}");
        }

        if (playlist.Count > 1)
        {
            arguments.Add($"--playlist-start={Math.Clamp(startIndex, 0, playlist.Count - 1).ToString(CultureInfo.InvariantCulture)}");
        }

        foreach (var filePath in playlist)
        {
            arguments.Add(filePath);
        }

        return arguments;
    }

    public static string CreateInputConfigFile()
    {
        var configPath = Path.Combine(Path.GetTempPath(), $"klipper-mpv-input-{Guid.NewGuid():N}.conf");
        File.WriteAllLines(configPath,
        [
            "MBTN_LEFT cycle pause",
            "LEFT playlist-prev",
            "RIGHT playlist-next"
        ]);

        return configPath;
    }

}
