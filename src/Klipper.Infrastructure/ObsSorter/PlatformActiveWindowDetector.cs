using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Klipper.Infrastructure.ObsSorter;

public sealed partial class PlatformActiveWindowDetector : IActiveWindowDetector
{
    private string lastLinuxWindowId = string.Empty;
    private WindowContext lastLinuxContext = WindowContext.Empty;

    public WindowContext GetActiveWindow()
    {
        if (OperatingSystem.IsWindows())
        {
            return WindowsNative.GetForegroundWindowContext();
        }

        if (OperatingSystem.IsLinux())
        {
            return GetLinuxActiveWindow();
        }

        return WindowContext.Empty;
    }

    public bool IsFilmPlayerActive(WindowContext activeWindow)
    {
        if (IsVlcContext(activeWindow))
        {
            return true;
        }

        if (OperatingSystem.IsLinux())
        {
            var output = RunShortCommand("xdotool", ["search", "--onlyvisible", "--class", "vlc"]);
            return !string.IsNullOrWhiteSpace(output);
        }

        return false;
    }

    private static bool IsVlcContext(WindowContext context)
    {
        return context.ProcessName.Contains("vlc", StringComparison.OrdinalIgnoreCase)
            || context.WindowClass.Contains("vlc", StringComparison.OrdinalIgnoreCase);
    }

    private WindowContext GetLinuxActiveWindow()
    {
        var rootOutput = RunShortCommand("xprop", ["-root", "_NET_ACTIVE_WINDOW"]);
        var match = ActiveWindowHexRegex().Match(rootOutput);
        var windowId = match.Success ? match.Groups[1].Value : string.Empty;

        if (string.IsNullOrEmpty(windowId) || string.Equals(windowId, "0x0", StringComparison.OrdinalIgnoreCase))
        {
            lastLinuxWindowId = string.Empty;
            lastLinuxContext = WindowContext.Empty;
            return WindowContext.Empty;
        }

        if (string.Equals(windowId, lastLinuxWindowId, StringComparison.Ordinal))
        {
            return lastLinuxContext;
        }

        var props = RunShortCommand("xprop", ["-id", windowId, "_NET_WM_PID", "WM_CLASS", "_NET_WM_NAME"]);
        if (string.IsNullOrWhiteSpace(props))
        {
            lastLinuxWindowId = windowId;
            lastLinuxContext = WindowContext.Empty;
            return WindowContext.Empty;
        }

        var pid = string.Empty;
        var wmClass = string.Empty;
        var title = string.Empty;

        foreach (var line in props.Split('\n'))
        {
            if (line.StartsWith("_NET_WM_PID", StringComparison.Ordinal))
            {
                var pidMatch = PidRegex().Match(line);
                if (pidMatch.Success) pid = pidMatch.Groups[1].Value;
            }
            else if (line.StartsWith("WM_CLASS", StringComparison.Ordinal))
            {
                wmClass = line.Trim();
            }
            else if (line.StartsWith("_NET_WM_NAME", StringComparison.Ordinal))
            {
                title = line.Trim();
            }
        }

        var processName = string.IsNullOrEmpty(pid)
            ? string.Empty
            : RunShortCommand("ps", ["-p", pid, "-o", "comm="]).Trim().Trim('"');

        lastLinuxWindowId = windowId;
        lastLinuxContext = new WindowContext(processName, wmClass, title);
        return lastLinuxContext;
    }

    private static string RunShortCommand(string fileName, IReadOnlyList<string> args)
    {
        try
        {
            var startInfo = new ProcessStartInfo(fileName)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            using var process = Process.Start(startInfo);
            if (process is null)
            {
                return string.Empty;
            }

            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(1500))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return string.Empty;
            }

            return process.ExitCode == 0 ? output : string.Empty;
        }
        catch
        {
            return string.Empty;
        }
    }

    [GeneratedRegex(@"window id # (0x[0-9a-fA-F]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ActiveWindowHexRegex();

    [GeneratedRegex(@"= (\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex PidRegex();

    private static class WindowsNative
    {
        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        public static WindowContext GetForegroundWindowContext()
        {
            try
            {
                var hwnd = GetForegroundWindow();
                if (hwnd == IntPtr.Zero)
                {
                    return WindowContext.Empty;
                }

                var titleBuilder = new StringBuilder(512);
                _ = GetWindowText(hwnd, titleBuilder, titleBuilder.Capacity);

                var classBuilder = new StringBuilder(256);
                _ = GetClassName(hwnd, classBuilder, classBuilder.Capacity);

                _ = GetWindowThreadProcessId(hwnd, out var pid);
                var processName = string.Empty;
                if (pid != 0)
                {
                    try
                    {
                        using var process = Process.GetProcessById((int)pid);
                        processName = process.ProcessName;
                    }
                    catch
                    {
                        // Process may have exited or denied access.
                    }
                }

                return new WindowContext(
                    processName,
                    classBuilder.ToString(),
                    titleBuilder.ToString());
            }
            catch
            {
                return WindowContext.Empty;
            }
        }
    }
}
