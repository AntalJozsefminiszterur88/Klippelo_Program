using System.Text;
using Klipper.Core.Models;

namespace Klipper.Web.Api.Services;

public sealed record AutostartStatus(bool IsEnabled, string? EntryPath, string? LastError);

public sealed class AutostartService
{
    private const string LinuxEntryFileName = "klippelo-program-background.desktop";
    private const string LegacyLinuxEntryFileName = "klipper-pro-background.desktop";
    private const string WindowsEntryFileName = "KlippeloProgramBackground.vbs";
    private const string LegacyWindowsEntryFileName = "KlipperProBackground.vbs";

    private readonly AppUpdateService updateService;
    private readonly IHostEnvironment environment;
    private readonly ILogger<AutostartService> logger;
    private readonly string? targetDirectoryOverride;
    private readonly bool? isWindowsOverride;
    private readonly bool? isLinuxOverride;
    private readonly (string Mode, string? RepoRoot)? installModeOverride;
    private readonly string? appBaseDirOverride;
    private readonly object gate = new();

    private string? lastError;

    public AutostartService(
        AppUpdateService updateService,
        IHostEnvironment environment,
        ILogger<AutostartService> logger)
    {
        this.updateService = updateService;
        this.environment = environment;
        this.logger = logger;
    }

    private AutostartService(
        AppUpdateService updateService,
        IHostEnvironment environment,
        ILogger<AutostartService> logger,
        string targetDirectoryOverride,
        bool isWindows,
        bool isLinux,
        (string Mode, string? RepoRoot) installModeOverride,
        string appBaseDirOverride)
    {
        this.updateService = updateService;
        this.environment = environment;
        this.logger = logger;
        this.targetDirectoryOverride = targetDirectoryOverride;
        this.isWindowsOverride = isWindows;
        this.isLinuxOverride = isLinux;
        this.installModeOverride = installModeOverride;
        this.appBaseDirOverride = appBaseDirOverride;
    }

    public static AutostartService CreateForTesting(
        AppUpdateService updateService,
        IHostEnvironment environment,
        ILogger<AutostartService> logger,
        string targetDirectoryOverride,
        bool isWindows,
        bool isLinux,
        string installMode,
        string? repoRoot,
        string appBaseDirOverride)
    {
        return new AutostartService(
            updateService,
            environment,
            logger,
            targetDirectoryOverride,
            isWindows,
            isLinux,
            (installMode, repoRoot),
            appBaseDirOverride);
    }

    public static bool ShouldEnable(AppSettings settings)
    {
        if (!settings.KeepRunningInBackgroundWhenObs)
        {
            return false;
        }

        var mode = ClipSourceModes.Normalize(settings.ClipSourceMode);
        if (string.Equals(mode, ClipSourceModes.BuiltIn, StringComparison.Ordinal))
        {
            // Beépített rögzítő: bejelentkezéskor csendben induljon a felvétel és a szortírozás.
            return !string.IsNullOrWhiteSpace(settings.SourceRootPath);
        }

        return string.Equals(mode, ClipSourceModes.Obs, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(settings.ObsOutputPath);
    }

    public AutostartStatus GetStatus()
    {
        lock (gate)
        {
            var entryPath = ResolveEntryPath();
            var exists = !string.IsNullOrWhiteSpace(entryPath) && File.Exists(entryPath);
            return new AutostartStatus(exists, entryPath, lastError);
        }
    }

    public AutostartStatus Sync(AppSettings settings)
    {
        lock (gate)
        {
            if (environment.IsEnvironment("Testing") && string.IsNullOrWhiteSpace(targetDirectoryOverride))
            {
                return GetStatus();
            }

            var entryPath = ResolveEntryPath();
            if (string.IsNullOrWhiteSpace(entryPath))
            {
                return new AutostartStatus(false, null, null);
            }

            var shouldEnable = ShouldEnable(settings);

            try
            {
                CleanupLegacyEntry(entryPath);

                if (shouldEnable)
                {
                    var content = BuildEntryContent();
                    var parentDir = Path.GetDirectoryName(entryPath)!;
                    Directory.CreateDirectory(parentDir);

                    if (!File.Exists(entryPath) || !string.Equals(File.ReadAllText(entryPath), content, StringComparison.Ordinal))
                    {
                        File.WriteAllText(entryPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
                        logger.LogInformation("Automatikus indítás beállítva: {EntryPath}", entryPath);
                    }
                }
                else if (File.Exists(entryPath))
                {
                    File.Delete(entryPath);
                    logger.LogInformation("Automatikus indítás eltávolítva: {EntryPath}", entryPath);
                }

                lastError = null;
                return new AutostartStatus(File.Exists(entryPath), entryPath, null);
            }
            catch (Exception error)
            {
                lastError = error.Message;
                logger.LogWarning(error, "Nem sikerült szinkronizálni az automatikus indítást: {EntryPath}", entryPath);
                return new AutostartStatus(File.Exists(entryPath), entryPath, lastError);
            }
        }
    }

    private void CleanupLegacyEntry(string entryPath)
    {
        var parentDir = Path.GetDirectoryName(entryPath);
        if (string.IsNullOrWhiteSpace(parentDir))
        {
            return;
        }

        var legacyName = IsWindows ? LegacyWindowsEntryFileName : LegacyLinuxEntryFileName;
        var legacyPath = Path.Combine(parentDir, legacyName);
        if (File.Exists(legacyPath))
        {
            File.Delete(legacyPath);
            logger.LogInformation("Régi automatikus indítás eltávolítva: {LegacyPath}", legacyPath);
        }
    }

    private bool IsWindows => isWindowsOverride ?? OperatingSystem.IsWindows();

    private bool IsLinux => isLinuxOverride ?? OperatingSystem.IsLinux();

    private string? ResolveEntryPath()
    {
        if (IsWindows)
        {
            var startupDir = targetDirectoryOverride
                ?? Environment.GetFolderPath(Environment.SpecialFolder.Startup);
            return string.IsNullOrWhiteSpace(startupDir)
                ? null
                : Path.Combine(startupDir, WindowsEntryFileName);
        }

        if (IsLinux)
        {
            var autostartDir = targetDirectoryOverride
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "autostart");
            return string.IsNullOrWhiteSpace(autostartDir)
                ? null
                : Path.Combine(autostartDir, LinuxEntryFileName);
        }

        return null;
    }

    private string BuildEntryContent()
    {
        var (mode, repoRoot) = installModeOverride ?? updateService.DetectInstallMode();
        var appDir = (appBaseDirOverride ?? AppContext.BaseDirectory)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        if (IsWindows)
        {
            if (string.Equals(mode, "git", StringComparison.Ordinal) && repoRoot is not null)
            {
                var startPs1 = Path.Combine(repoRoot, "web", "start.ps1");
                if (File.Exists(startPs1) || !string.IsNullOrWhiteSpace(targetDirectoryOverride))
                {
                    var winStartPs1 = !string.IsNullOrWhiteSpace(targetDirectoryOverride)
                        ? $"{repoRoot.TrimEnd('\\', '/')}\\web\\start.ps1"
                        : startPs1;
                    var escaped = winStartPs1.Replace("\"", "\"\"");
                    return string.Join('\n',
                    [
                        "Set sh = CreateObject(\"WScript.Shell\")",
                        $"sh.Run \"powershell.exe -NoProfile -WindowStyle Hidden -ExecutionPolicy Bypass -File \"\"{escaped}\"\" -NoBrowser\", 0, False",
                    ]) + "\n";
                }
            }

            var exePath = (!string.IsNullOrWhiteSpace(targetDirectoryOverride)
                ? $"{appDir.TrimEnd('\\', '/')}\\Klipper.Web.Api.exe"
                : Path.Combine(appDir, "Klipper.Web.Api.exe")).Replace("\"", "\"\"");
            var escapedAppDir = appDir.Replace("\"", "\"\"");
            return string.Join('\n',
            [
                "Set sh = CreateObject(\"WScript.Shell\")",
                $"sh.CurrentDirectory = \"{escapedAppDir}\"",
                "Set env = sh.Environment(\"Process\")",
                "env(\"ASPNETCORE_URLS\") = \"http://127.0.0.1:5188\"",
                "env(\"WebUi__OpenBrowserOnStartup\") = \"false\"",
                $"sh.Run \"\"\"{exePath}\"\"\", 0, False",
            ]) + "\n";
        }

        if (string.Equals(mode, "git", StringComparison.Ordinal) && repoRoot is not null)
        {
            var startSh = Path.Combine(repoRoot, "web", "start.sh");
            var webDir = Path.Combine(repoRoot, "web");
            var iconPath = Path.Combine(repoRoot, "icon.ico");
            if (File.Exists(startSh) || !string.IsNullOrWhiteSpace(targetDirectoryOverride))
            {
                var lines = new List<string>
                {
                    "[Desktop Entry]",
                    "Version=1.0",
                    "Type=Application",
                    "Terminal=false",
                    "Name=Klippelő Program Background",
                    "Comment=OBS klip szortírozó háttérfolyamat",
                    $"Exec=/bin/bash \"{startSh}\" --no-browser",
                    $"Path={webDir}",
                    "X-GNOME-Autostart-enabled=true",
                };
                if (File.Exists(iconPath))
                {
                    lines.Add($"Icon={iconPath}");
                }
                return string.Join('\n', lines) + "\n";
            }
        }

        var binaryPath = Path.Combine(appDir, "Klipper.Web.Api");
        var releaseIcon = Path.Combine(appDir, "icon.ico");
        var releaseLines = new List<string>
        {
            "[Desktop Entry]",
            "Version=1.0",
            "Type=Application",
            "Terminal=false",
            "Name=Klippelő Program Background",
            "Comment=OBS klip szortírozó háttérfolyamat",
            $"Exec=/usr/bin/env ASPNETCORE_URLS=http://127.0.0.1:5188 WebUi__OpenBrowserOnStartup=false \"{binaryPath}\"",
            $"Path={appDir}",
            "X-GNOME-Autostart-enabled=true",
        };
        if (File.Exists(releaseIcon))
        {
            releaseLines.Add($"Icon={releaseIcon}");
        }
        return string.Join('\n', releaseLines) + "\n";
    }
}
