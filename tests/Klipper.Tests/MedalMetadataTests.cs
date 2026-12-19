using Klipper.Core.Models;
using Klipper.Infrastructure.Medal;

namespace Klipper.Tests;

public sealed class MedalMetadataTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-medal-tests", Guid.NewGuid().ToString("N"));

    public MedalMetadataTests()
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
    public async Task ReadTitlesAsync_ExtractsNestedWindowsAndUnixClipTitles()
    {
        var clipsJson = Path.Combine(root, "clips.json");
        await File.WriteAllTextAsync(clipsJson, """
            {
              "clips": {
                "clip1": {
                  "localContentUrl": "C:\\Medal\\Clips\\GameA\\MedalTVGameA20261218.mp4",
                  "contentTitle": "  Epic Clutch  "
                },
                "nested": [
                  {
                    "FilePath": "/mnt/medal/GameB/clip_two.mp4",
                    "GameTitle": "Funny Moment"
                  }
                ]
              }
            }
            """);

        var reader = new MedalClipMetadataReader();
        var titles = await reader.ReadTitlesAsync(clipsJson);

        Assert.Equal("Epic Clutch", titles["MedalTVGameA20261218.mp4"]);
        Assert.Equal("Funny Moment", titles["clip_two.mp4"]);
    }

    [Fact]
    public void AppSettings_KeepsObsAndMedalSourceRootsSeparate()
    {
        var settings = new AppSettings(
            SourceRootPath: "/mnt/obs",
            ExportRootPath: "/mnt/exports",
            ServerUrl: AppSettings.DefaultServerUrl,
            ClipSourceMode: ClipSourceModes.Obs,
            ObsOutputPath: "/mnt/obs/Incoming",
            KeepRunningInBackgroundWhenObs: true,
            MedalClipsJsonPath: "/mnt/medal/clips.json",
            MedalSourceRootPath: "/mnt/medal");

        Assert.Equal("/mnt/obs", settings.GetActiveSourceRootPath());

        var medalSettings = settings with { ClipSourceMode = ClipSourceModes.Medal };
        Assert.Equal("/mnt/medal", medalSettings.GetActiveSourceRootPath());
        Assert.Equal("/mnt/obs", medalSettings.SourceRootPath);

        var emptyMedal = medalSettings with { MedalSourceRootPath = "" };
        Assert.Equal(string.Empty, emptyMedal.GetActiveSourceRootPath());
    }
}
