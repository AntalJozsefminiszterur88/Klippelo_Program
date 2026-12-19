using Klipper.Core.Models;
using Klipper.Web.Api.Services;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klipper.Tests;

public sealed class AutostartServiceTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-autostart-tests", Guid.NewGuid().ToString("N"));

    public AutostartServiceTests()
    {
        Directory.CreateDirectory(root);
    }

    public void Dispose()
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void LinuxAutostart_CreatesAndRemovesDesktopFileForObsAndMedalModes()
    {
        var autostartDir = Path.Combine(root, "linux-autostart");
        var repoRoot = Path.Combine(root, "repo");
        Directory.CreateDirectory(repoRoot);

        var service = CreateService(
            targetDir: autostartDir,
            isWindows: false,
            isLinux: true,
            installMode: "git",
            repoRoot: repoRoot,
            appBaseDir: repoRoot);

        var obsSettings = new AppSettings(
            SourceRootPath: "/tmp/obs",
            ExportRootPath: "/tmp/out",
            ServerUrl: AppSettings.DefaultServerUrl,
            ClipSourceMode: ClipSourceModes.Obs,
            ObsOutputPath: "/tmp/obs/Incoming",
            KeepRunningInBackgroundWhenObs: true);

        var legacyPath = Path.Combine(autostartDir, "klipper-pro-background.desktop");
        Directory.CreateDirectory(autostartDir);
        File.WriteAllText(legacyPath, "old");

        var enabled = service.Sync(obsSettings);
        Assert.True(enabled.IsEnabled);
        Assert.NotNull(enabled.EntryPath);
        Assert.True(File.Exists(enabled.EntryPath));
        Assert.False(File.Exists(legacyPath));

        var content = File.ReadAllText(enabled.EntryPath!);
        Assert.Contains("--no-browser", content);
        Assert.Contains("X-GNOME-Autostart-enabled=true", content);

        var medalDisabled = service.Sync(obsSettings with { ClipSourceMode = ClipSourceModes.Medal });
        Assert.False(medalDisabled.IsEnabled);
        Assert.False(File.Exists(enabled.EntryPath));

        // Release mode Linux test
        var releaseService = CreateService(
            targetDir: autostartDir,
            isWindows: false,
            isLinux: true,
            installMode: "release",
            repoRoot: null,
            appBaseDir: "/opt/klipper");

        var releaseEnabled = releaseService.Sync(obsSettings);
        Assert.True(releaseEnabled.IsEnabled);
        var releaseContent = File.ReadAllText(releaseEnabled.EntryPath!);
        Assert.Contains("WebUi__OpenBrowserOnStartup=false", releaseContent);
        Assert.Contains("/opt/klipper/Klipper.Web.Api", releaseContent);

        var bgDisabled = releaseService.Sync(obsSettings with { KeepRunningInBackgroundWhenObs = false });
        Assert.False(bgDisabled.IsEnabled);
        Assert.False(File.Exists(releaseEnabled.EntryPath));
    }

    [Fact]
    public void WindowsAutostart_CreatesAndRemovesHiddenVbsScript()
    {
        var startupDir = Path.Combine(root, "win-startup");
        var service = CreateService(
            targetDir: startupDir,
            isWindows: true,
            isLinux: false,
            installMode: "git",
            repoRoot: @"C:\Tools\Klippelo_Program",
            appBaseDir: @"C:\Tools\Klippelo_Program");

        var obsSettings = new AppSettings(
            SourceRootPath: @"C:\Clips",
            ExportRootPath: @"C:\Exports",
            ServerUrl: AppSettings.DefaultServerUrl,
            ClipSourceMode: ClipSourceModes.Obs,
            ObsOutputPath: @"C:\Clips\Incoming",
            KeepRunningInBackgroundWhenObs: true);

        var enabled = service.Sync(obsSettings);
        Assert.True(enabled.IsEnabled);
        Assert.True(File.Exists(enabled.EntryPath));

        var content = File.ReadAllText(enabled.EntryPath!);
        Assert.Contains("-NoBrowser", content);
        Assert.Contains("0, False", content);
        Assert.Contains(@"C:\Tools\Klippelo_Program\web\start.ps1", content);

        var releaseService = CreateService(
            targetDir: startupDir,
            isWindows: true,
            isLinux: false,
            installMode: "release",
            repoRoot: null,
            appBaseDir: @"C:\Program Files\KlippeloProgram");

        var releaseEnabled = releaseService.Sync(obsSettings);
        var releaseContent = File.ReadAllText(releaseEnabled.EntryPath!);
        Assert.Contains("WebUi__OpenBrowserOnStartup", releaseContent);
        Assert.Contains(@"C:\Program Files\KlippeloProgram\Klipper.Web.Api.exe", releaseContent);
        Assert.Contains("0, False", releaseContent);

        var removed = releaseService.Sync(obsSettings with { ObsOutputPath = "" });
        Assert.False(removed.IsEnabled);
        Assert.False(File.Exists(releaseEnabled.EntryPath));
    }

    private static AutostartService CreateService(
        string targetDir,
        bool isWindows,
        bool isLinux,
        string installMode,
        string? repoRoot,
        string appBaseDir)
    {
        var env = new FakeHostEnvironment();
        var lifetime = new FakeApplicationLifetime();
        var operations = new WorkspaceOperationCoordinator();
        var updateService = new AppUpdateService(
            new FakeHttpClientFactory(),
            operations,
            lifetime,
            NullLogger<AppUpdateService>.Instance);

        return AutostartService.CreateForTesting(
            updateService,
            env,
            NullLogger<AutostartService>.Instance,
            targetDir,
            isWindows,
            isLinux,
            installMode,
            repoRoot,
            appBaseDir);
    }

    private sealed class FakeHostEnvironment : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = Environments.Development;
        public string ApplicationName { get; set; } = "Klipper.Tests";
        public string ContentRootPath { get; set; } = string.Empty;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }

    private sealed class FakeHttpClientFactory : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new();
    }

    private sealed class FakeApplicationLifetime : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
