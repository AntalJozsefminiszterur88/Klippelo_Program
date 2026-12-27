using System.Text.Json;
using System.Text.Json.Nodes;
using Klipper.Core.Models;
using Klipper.Infrastructure.Capture;
using Klipper.Infrastructure.Utilities;
using Klipper.Web.Api.Endpoints;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class BuiltInCaptureTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-capture-tests", Guid.NewGuid().ToString("N"));

    public BuiltInCaptureTests()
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

    [Theory]
    [InlineData("builtin", ClipSourceModes.BuiltIn)]
    [InlineData(" BuiltIn ", ClipSourceModes.BuiltIn)]
    [InlineData("medal", ClipSourceModes.Medal)]
    [InlineData("obs", ClipSourceModes.Obs)]
    [InlineData("something-else", ClipSourceModes.Obs)]
    [InlineData(null, ClipSourceModes.Obs)]
    public void ClipSourceModes_Normalize_KnowsBuiltIn(string? value, string expected)
    {
        Assert.Equal(expected, ClipSourceModes.Normalize(value));
    }

    [Fact]
    public void ClipSourceModes_HasBackgroundWork_ForObsAndBuiltInOnly()
    {
        Assert.True(ClipSourceModes.HasBackgroundWork(ClipSourceModes.Obs));
        Assert.True(ClipSourceModes.HasBackgroundWork(ClipSourceModes.BuiltIn));
        Assert.False(ClipSourceModes.HasBackgroundWork(ClipSourceModes.Medal));
    }

    [Fact]
    public void BuiltInMode_UsesSourceRootAndHiddenIncomingFolder()
    {
        var settings = new AppSettings(
            SourceRootPath: root,
            ExportRootPath: string.Empty,
            ServerUrl: AppSettings.DefaultServerUrl,
            ClipSourceMode: ClipSourceModes.BuiltIn,
            ObsOutputPath: Path.Combine(root, "ignored-obs-folder"));

        Assert.Equal(root, settings.GetActiveSourceRootPath());
        Assert.Equal(Path.Combine(root, ".klipper-incoming"), settings.GetBuiltInIncomingPath());
        Assert.True(BuiltInCaptureHostedService.IsConfigured(settings));

        Assert.False(BuiltInCaptureHostedService.IsConfigured(settings with { SourceRootPath = "  " }));
        Assert.False(BuiltInCaptureHostedService.IsConfigured(settings with { ClipSourceMode = ClipSourceModes.Obs }));
        Assert.Equal(string.Empty, (settings with { SourceRootPath = string.Empty }).GetBuiltInIncomingPath());
    }

    [Fact]
    public void Autostart_IsWantedInBuiltInMode_WithoutAnObsFolder()
    {
        var settings = new AppSettings(
            SourceRootPath: root,
            ExportRootPath: string.Empty,
            ServerUrl: AppSettings.DefaultServerUrl,
            ClipSourceMode: ClipSourceModes.BuiltIn,
            KeepRunningInBackgroundWhenObs: true);

        Assert.True(AutostartService.ShouldEnable(settings));
        Assert.False(AutostartService.ShouldEnable(settings with { KeepRunningInBackgroundWhenObs = false }));
        Assert.False(AutostartService.ShouldEnable(settings with { SourceRootPath = string.Empty }));
        Assert.False(AutostartService.ShouldEnable(settings with { ClipSourceMode = ClipSourceModes.Medal }));

        // OBS módban továbbra is az OBS kimeneti mappa a feltétel.
        Assert.False(AutostartService.ShouldEnable(settings with { ClipSourceMode = ClipSourceModes.Obs }));
        Assert.True(AutostartService.ShouldEnable(
            settings with { ClipSourceMode = ClipSourceModes.Obs, ObsOutputPath = Path.Combine(root, "obs") }));
    }

    [Fact]
    public void BuiltInCaptureSettings_Normalized_ClampsAndFallsBack()
    {
        var normalized = new BuiltInCaptureSettings
        {
            Fps = 1000,
            Codec = "  HEVC ",
            BitrateKbps = 5,
            MaxHeight = -3,
            VideoBackend = "wayland",
            ShortClipSeconds = 0,
            LongClipSeconds = 100000,
            ShortClipHotkey = "  Ctrl+F9 ",
            SystemVolumePercent = 900,
            MicrophoneVolumePercent = -5,
            AudioOffsetMs = 9999,
            SaveSoundVolumePercent = 300,
        }.Normalized();

        Assert.Equal(240, normalized.Fps);
        Assert.Equal("hevc", normalized.Codec);
        Assert.Equal(1000, normalized.BitrateKbps);
        Assert.Equal(0, normalized.MaxHeight);
        Assert.Equal("auto", normalized.VideoBackend);
        Assert.Equal(15, normalized.ShortClipSeconds);
        Assert.Equal(300, normalized.LongClipSeconds);
        Assert.Equal("Ctrl+F9", normalized.ShortClipHotkey);
        Assert.Equal(200, normalized.SystemVolumePercent);
        Assert.Equal(0, normalized.MicrophoneVolumePercent);
        Assert.Equal(500, normalized.AudioOffsetMs);
        Assert.Equal(100, normalized.SaveSoundVolumePercent);
        Assert.Equal(300, normalized.LongestClipSeconds);
    }

    [Fact]
    public void Settings_JsonRoundTrip_KeepsBuiltInCaptureAndReadsOldFiles()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var settings = new AppSettings(
            SourceRootPath: root,
            ExportRootPath: string.Empty,
            ServerUrl: AppSettings.DefaultServerUrl,
            ClipSourceMode: ClipSourceModes.BuiltIn,
            BuiltInCapture: new BuiltInCaptureSettings { Fps = 120, Codec = "av1", LongClipHotkey = "Ctrl+Shift+KeyK" });

        var json = JsonSerializer.Serialize(settings, options);
        Assert.DoesNotContain("longestClipSeconds", json);

        var restored = JsonSerializer.Deserialize<AppSettings>(json, options)!.Normalized();
        Assert.Equal(ClipSourceModes.BuiltIn, restored.ClipSourceMode);
        Assert.Equal(120, restored.BuiltInCapture.Fps);
        Assert.Equal("av1", restored.BuiltInCapture.Codec);
        Assert.Equal("Ctrl+Shift+KeyK", restored.BuiltInCapture.LongClipHotkey);

        // Egy régi (a beépített rögzítő előtti) beállításfájl is betölthető, alapértékekkel.
        var legacy = JsonSerializer.Deserialize<AppSettings>(
            """{"sourceRootPath":"/clips","exportRootPath":"","serverUrl":"https://example.test","clipSourceMode":"obs"}""",
            options)!.Normalized();
        Assert.Equal(ClipSourceModes.Obs, legacy.ClipSourceMode);
        Assert.Equal(60, legacy.BuiltInCapture.Fps);
        Assert.Equal("PageDown", legacy.BuiltInCapture.ShortClipHotkey);
    }

    [Fact]
    public void CaptureConfigBuilder_BuildsEngineConfig()
    {
        var settings = new AppSettings(
            SourceRootPath: root,
            ExportRootPath: string.Empty,
            ServerUrl: AppSettings.DefaultServerUrl,
            ClipSourceMode: ClipSourceModes.BuiltIn,
            BuiltInCapture: new BuiltInCaptureSettings
            {
                ShortClipSeconds = 15,
                LongClipSeconds = 30,
                SystemVolumePercent = 150,
                LongClipHotkey = string.Empty,
            });

        var config = CaptureConfigBuilder.Build(settings, Path.Combine(root, "capture", "klipper-capture"));

        Assert.Equal(Path.Combine(root, ".klipper-incoming"), config["outputDir"]!.GetValue<string>());
        Assert.Equal("Replay", config["filePrefix"]!.GetValue<string>());
        Assert.Equal(35, config["replay"]!["bufferSeconds"]!.GetValue<int>());
        Assert.Equal(60, config["video"]!["fps"]!.GetValue<int>());
        Assert.Equal(1.5, config["audio"]!["systemVolume"]!.GetValue<double>(), precision: 6);

        // Az üres gyorsbillentyű kimarad; a rövid klip a hosszát is megkapja a nevében.
        var hotkeys = Assert.IsType<JsonArray>(config["hotkeys"]);
        var only = Assert.Single(hotkeys);
        Assert.Equal("PageDown", only!["keys"]!.GetValue<string>());
        Assert.Equal(15, only["seconds"]!.GetValue<int>());
        Assert.Equal("_15s", only["suffix"]!.GetValue<string>());

        // Ugyanazokból a beállításokból bájtra azonos konfiguráció lesz: erre épül,
        // hogy a motort csak valódi változáskor indítjuk újra.
        var again = CaptureConfigBuilder.Build(settings, Path.Combine(root, "capture", "klipper-capture"));
        Assert.Equal(config.ToJsonString(), again.ToJsonString());
    }

    [Fact]
    public void CaptureEngineLocator_FindsPackagedEngineNextToTheApp()
    {
        var appDir = Path.Combine(root, "app");
        var dataDir = Path.Combine(root, "data");
        Directory.CreateDirectory(Path.Combine(appDir, "capture"));
        var paths = new AppDataPaths(dataDir);

        var previous = Environment.GetEnvironmentVariable(CaptureEngineLocator.EnvironmentVariable);
        Environment.SetEnvironmentVariable(CaptureEngineLocator.EnvironmentVariable, null);
        try
        {
            Assert.Null(CaptureEngineLocator.Find(paths, appDir));

            var packaged = Path.Combine(appDir, "capture", CaptureEngineLocator.ExecutableName);
            File.WriteAllText(packaged, "stub");
            Assert.Equal(Path.GetFullPath(packaged), CaptureEngineLocator.Find(paths, appDir));
            Assert.Equal(
                Path.Combine(appDir, "capture", "klipper-kms-helper"),
                CaptureEngineLocator.GetKmsHelperPath(packaged));

            // A környezeti változó mindent felülír (fejlesztéshez).
            var custom = Path.Combine(root, "custom-engine");
            File.WriteAllText(custom, "stub");
            Environment.SetEnvironmentVariable(CaptureEngineLocator.EnvironmentVariable, custom);
            Assert.Equal(Path.GetFullPath(custom), CaptureEngineLocator.Find(paths, appDir));
        }
        finally
        {
            Environment.SetEnvironmentVariable(CaptureEngineLocator.EnvironmentVariable, previous);
        }
    }

    [Theory]
    [InlineData("http://127.0.0.1:5188", true)]
    [InlineData("http://localhost:5173", true)]
    [InlineData("http://[::1]:5188", true)]
    [InlineData("https://example.com", false)]
    [InlineData("http://127.0.0.1.example.com", false)]
    [InlineData("null", false)]
    public void CaptureEndpoints_OnlyLocalOriginsMayControlTheRecorder(string origin, bool expected)
    {
        Assert.Equal(expected, CaptureEndpoints.IsLocalOrigin(origin));
    }
}
