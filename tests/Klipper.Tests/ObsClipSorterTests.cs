using System.Text.Json;
using Klipper.Core.Models;
using Klipper.Infrastructure.ObsSorter;
using Klipper.Infrastructure.Settings;
using Klipper.Infrastructure.Utilities;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klipper.Tests;

public sealed class ObsClipSorterTests : IDisposable
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-obs-sorter-tests", Guid.NewGuid().ToString("N"));

    public ObsClipSorterTests()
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
    public async Task LegacyThreeFieldSettingsDeserializeWithObsDefaults()
    {
        var appData = new AppDataPaths(Path.Combine(root, "appdata"));
        appData.EnsureCreated();
        await File.WriteAllTextAsync(appData.SettingsFilePath, """
            {
              "sourceRootPath": "/tmp/obs",
              "exportRootPath": "/tmp/out",
              "serverUrl": "https://example.test"
            }
            """);

        var store = new JsonAppSettingsStore(appData);
        var loaded = await store.LoadAsync();

        Assert.Equal("/tmp/obs", loaded.SourceRootPath);
        Assert.Equal("/tmp/out", loaded.ExportRootPath);
        Assert.Equal("https://example.test", loaded.ServerUrl);
        Assert.Equal(ClipSourceModes.Obs, loaded.ClipSourceMode);
        Assert.True(loaded.KeepRunningInBackgroundWhenObs);
        Assert.Equal(string.Empty, loaded.ObsOutputPath);
        Assert.Equal(string.Empty, loaded.MedalClipsJsonPath);
    }

    [Fact]
    public void GameMatcherIndex_ParsesSteamAcfAndMatchesSequelsAndShortAliases()
    {
        var library = Path.Combine(root, "steam");
        var steamApps = Directory.CreateDirectory(Path.Combine(library, "steamapps")).FullName;

        File.WriteAllText(Path.Combine(steamApps, "appmanifest_1158310.acf"), """
            "AppState"
            {
                "appid"     "1158310"
                "name"      "Crusader Kings III"
                "installdir" "Crusader Kings III"
            }
            """);

        File.WriteAllText(Path.Combine(steamApps, "appmanifest_203770.acf"), """
            "AppState"
            {
                "appid"     "203770"
                "name"      "Crusader Kings II"
                "installdir" "Crusader Kings II"
            }
            """);

        File.WriteAllText(Path.Combine(steamApps, "appmanifest_999.acf"), """
            "AppState"
            {
                "appid"     "999"
                "name"      "Proton Experimental"
                "installdir" "Proton - Experimental"
            }
            """);

        var index = GameMatcherIndex.BuildFromRoots([library]);

        Assert.Equal(
            "Crusader Kings III",
            index.Match(new WindowContext("ck3.exe", "SDL_app", "Crusader Kings III")));

        Assert.Equal(
            "Crusader Kings II",
            index.Match(new WindowContext("CK2game.exe", "Crusader Kings II", "Crusader Kings II")));

        Assert.Null(index.Match(new WindowContext("vlc", "vlc", "Movie.AVC.DTS.mkv - VLC media player")));
    }

    [Fact]
    public void Engine_SortsStartupAndLiveClipsIntoGameFilmAndDiscordFolders()
    {
        var incoming = Directory.CreateDirectory(Path.Combine(root, "incoming")).FullName;
        var output = Directory.CreateDirectory(Path.Combine(root, "output")).FullName;

        var startupClip = Path.Combine(incoming, "startup.mp4");
        File.WriteAllText(startupClip, "startup clip bytes");

        var detector = new FakeActiveWindowDetector();
        var index = GameMatcherIndex.FromEntries([("Factorio", ["factorio", "factorio.exe"])]);
        var engine = new ObsClipSorterEngine(
            detector,
            index,
            NullLogger.Instance,
            quietWindow: TimeSpan.Zero,
            contextSampleInterval: TimeSpan.Zero);

        engine.Configure(enabled: true, incoming, output, processExistingImmediately: true);
        var now = DateTimeOffset.UtcNow;

        // Startup orphan moves into fallback Discord folder without writing an origin file.
        engine.Tick(now);
        var sortedStartup = Path.Combine(output, "Discord", "startup.mp4");
        Assert.True(File.Exists(sortedStartup));
        Assert.False(File.Exists(Path.Combine(output, "Discord", ".startup.mp4.klipper-origin.json")));

        // Live game clip routes to Factorio and writes .klipper-origin.json.
        detector.Active = new WindowContext("factorio.exe", "\"steam_app_427520\"", "Factorio 2.0");
        var liveGame = Path.Combine(incoming, "game.mp4");
        File.WriteAllText(liveGame, "game bytes");
        engine.Tick(now.AddSeconds(1));
        engine.Tick(now.AddSeconds(2));

        var sortedGame = Path.Combine(output, "Factorio", "game.mp4");
        var originPath = Path.Combine(output, "Factorio", ".game.mp4.klipper-origin.json");
        Assert.True(File.Exists(sortedGame));
        Assert.True(File.Exists(originPath));
        using (var doc = JsonDocument.Parse(File.ReadAllText(originPath)))
        {
            Assert.False(string.IsNullOrWhiteSpace(doc.RootElement.GetProperty("windowKey").GetString()));
        }

        // Film player active routes to Film without writing origin file.
        detector.Active = new WindowContext("vlc", "vlc", "Movie.mkv - VLC");
        detector.FilmActive = true;
        var filmClip = Path.Combine(incoming, "film.mp4");
        File.WriteAllText(filmClip, "film bytes");
        engine.Tick(now.AddSeconds(3));
        engine.Tick(now.AddSeconds(4));

        Assert.True(File.Exists(Path.Combine(output, "Film", "film.mp4")));
        Assert.False(File.Exists(Path.Combine(output, "Film", ".film.mp4.klipper-origin.json")));
    }

    [Fact]
    public void Engine_WhenIncomingEqualsOutputRoot_DoesNotReprocessSortedSubfolderClips()
    {
        var sharedRoot = Directory.CreateDirectory(Path.Combine(root, "shared")).FullName;
        var existingSortedDir = Directory.CreateDirectory(Path.Combine(sharedRoot, "Factorio")).FullName;
        var alreadySorted = Path.Combine(existingSortedDir, "already.mp4");
        File.WriteAllText(alreadySorted, "existing");

        var newTopLevel = Path.Combine(sharedRoot, "new.mp4");
        File.WriteAllText(newTopLevel, "new");

        var detector = new FakeActiveWindowDetector
        {
            Active = new WindowContext("chrome", "chrome", "Browser"),
        };
        var index = GameMatcherIndex.FromEntries([]);
        var engine = new ObsClipSorterEngine(
            detector,
            index,
            NullLogger.Instance,
            quietWindow: TimeSpan.Zero,
            contextSampleInterval: TimeSpan.Zero);

        engine.Configure(enabled: true, sharedRoot, sharedRoot, processExistingImmediately: true);
        engine.Tick(DateTimeOffset.UtcNow);

        Assert.True(File.Exists(alreadySorted));
        Assert.True(File.Exists(Path.Combine(sharedRoot, "Discord", "new.mp4")));
        Assert.False(File.Exists(newTopLevel));
    }

    private sealed class FakeActiveWindowDetector : IActiveWindowDetector
    {
        public WindowContext Active { get; set; } = WindowContext.Empty;
        public bool FilmActive { get; set; }

        public WindowContext GetActiveWindow() => Active;
        public bool IsFilmPlayerActive(WindowContext activeWindow) => FilmActive;
    }
}
