using Klipper.Infrastructure.ObsHealth;
using Klipper.Infrastructure.ObsSorter;
using Microsoft.Extensions.Logging.Abstractions;

namespace Klipper.Tests;

public sealed class ObsHealthTests
{
    private const string SampleSources = """
        Source #54
        	State: RUNNING
        	Name: alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback
        	Description: fifine Microphone Mono
        	Mute: no
        	Volume: mono: 65536 / 100% / 0.00 dB
        Source #68
        	State: RUNNING
        	Name: easyeffects_sink.monitor
        	Mute: no
        	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
        Source #69
        	State: RUNNING
        	Name: easyeffects_source
        	Mute: no
        	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
        """;

    private const string SampleOutputs = """
        Source Output #203
        	Source: 68
        	Corked: no
        	Mute: no
        	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
        		application.name = "OBS"
        		media.name = "Desktop Audio"
        Source Output #204
        	Source: 69
        	Corked: no
        	Mute: no
        	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
        		application.name = "OBS"
        		media.name = "Mic/Aux"
        """;

    private const string SamplePwLinks = """
        alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback:capture_MONO
          |-> ee_sie_rnnoise:input_FL
          |-> ee_sie_rnnoise:input_FR
        easyeffects_sink:monitor_FL
          |-> OBS:input_FL
          |-> ee_soe_spectrum:input_FL
        easyeffects_source:capture_FL
          |-> OBS:input_FL
        """;

    private static ObsWsState CreateHealthyWs(
        bool replayActive = true,
        bool desktopMuted = false,
        double desktopVol = 1.0,
        bool micMuted = false,
        double micVol = 2.5,
        IReadOnlyDictionary<int, bool>? micTracks = null)
    {
        var defaultTracks = new Dictionary<int, bool> { [1] = true, [2] = false };
        return new ObsWsState(
            ReplayActive: replayActive,
            Desktop1: new ObsInputState("Desktop Audio", "easyeffects_sink.monitor", desktopMuted, desktopVol, defaultTracks),
            Mic1: new ObsInputState("Mic/Aux", "easyeffects_source", micMuted, micVol, micTracks ?? defaultTracks));
    }

    [Fact]
    public void ParsePactlSourcesOutputsAndPwLinks_ExtractsExpectedFields()
    {
        var sources = ObsAudioHealthEvaluator.ParsePactlSources(SampleSources);
        Assert.Equal(3, sources.Count);
        Assert.Equal("68", sources["easyeffects_sink.monitor"].Id);
        Assert.False(sources["easyeffects_source"].Muted);
        Assert.Equal(100, sources["easyeffects_source"].MaxVolumePercent);

        var outputs = ObsAudioHealthEvaluator.ParsePactlSourceOutputs(SampleOutputs);
        Assert.Equal(2, outputs.Count);
        Assert.Equal("OBS", outputs[0].ApplicationName);
        Assert.Equal("Desktop Audio", outputs[0].MediaName);
        Assert.Equal("68", outputs[0].SourceId);
        Assert.False(outputs[0].Corked);

        var links = ObsAudioHealthEvaluator.ParsePwLinks(SamplePwLinks);
        var upstream = ObsAudioHealthEvaluator.FindEasyEffectsUpstreamMics(links);
        Assert.Single(upstream);
        Assert.Contains("alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback", upstream);
    }

    [Fact]
    public void ParsePactlCardsAndFindUsbMicCardsNeedingRecovery_DetectsMissingPort()
    {
        const string sampleCards = """
            Card #45
            	Name: alsa_card.pci-0000_0f_00.6
            	Profiles:
            		input:analog-stereo: Analog Stereo Input (sinks: 0, sources: 1, priority: 65, available: no)
            	Active Profile: output:analog-stereo+input:analog-stereo
            Card #46
            	Name: alsa_card.usb-MV-SILICON_fifine_Microphone_20190808-00
            	Profiles:
            		off: Off (sinks: 0, sources: 0, priority: 0, available: yes)
            		input:mono-fallback: Mono Input (sinks: 0, sources: 1, priority: 1, available: yes)
            	Active Profile: input:mono-fallback
            """;

        var cards = ObsAudioHealthEvaluator.ParsePactlCards(sampleCards);
        Assert.Equal(2, cards.Count);
        Assert.Equal("input:mono-fallback", cards[1].ActiveProfile);
        Assert.Contains("input:mono-fallback", cards[1].AvailableInputProfiles);

        var healthyPw = "alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback:capture_MONO\n";
        Assert.Empty(ObsAudioHealthEvaluator.FindUsbMicCardsNeedingRecovery(cards, healthyPw));

        var missing = ObsAudioHealthEvaluator.FindUsbMicCardsNeedingRecovery(cards, "easyeffects_source:capture_FL\n");
        Assert.Single(missing);
        Assert.Equal(("alsa_card.usb-MV-SILICON_fifine_Microphone_20190808-00", "input:mono-fallback"), missing[0]);
    }

    [Fact]
    public void ParseVolumedetect_HandlesSilentNonSilentAndNoStream()
    {
        Assert.Equal((false, -0.8), ObsAudioHealthEvaluator.ParseVolumedetect("[Parsed_volumedetect_0] max_volume: -0.8 dB"));
        Assert.Equal((true, -91.0), ObsAudioHealthEvaluator.ParseVolumedetect("[Parsed_volumedetect_0] max_volume: -91.0 dB"));
        Assert.Equal((true, null), ObsAudioHealthEvaluator.ParseVolumedetect("Stream map '0:a:0' matches no streams."));
    }

    [Fact]
    public void ReadObsRecordingTracks_ParsesAdvancedBitmask()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"klipper-obs-test-{Guid.NewGuid():N}");
        var profileDir = Path.Combine(tempDir, "basic", "profiles", "TestProfile");
        Directory.CreateDirectory(profileDir);
        try
        {
            File.WriteAllText(Path.Combine(tempDir, "global.ini"), "[Basic]\nProfileDir=TestProfile\n");
            File.WriteAllText(Path.Combine(profileDir, "basic.ini"), "[Output]\nMode=Advanced\nFilenameFormatting=%CCYY-%MM\n[AdvOut]\nRecTracks=5\n");

            var tracks = ObsAudioHealthEvaluator.ReadObsRecordingTracks(tempDir);
            Assert.Equal([1, 3], tracks.OrderBy(t => t).ToArray());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void EvaluateHealth_CoversLinuxAndWindowsScenarios()
    {
        var sources = ObsAudioHealthEvaluator.ParsePactlSources(SampleSources);
        var outputs = ObsAudioHealthEvaluator.ParsePactlSourceOutputs(SampleOutputs);
        var links = ObsAudioHealthEvaluator.ParsePwLinks(SamplePwLinks);

        // Healthy Linux
        Assert.Empty(ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(), sources, outputs, links));

        // PipeWire crash: OBS running, source-outputs empty -> both broken
        var bothLost = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(), sources, [], links);
        Assert.Equal(["desktop_audio", "mic_audio"], bothLost.Select(i => i.Category).Distinct().OrderBy(c => c).ToArray());

        // Only Desktop Audio missing
        var onlyDesk = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(), sources, [outputs[1]], links);
        Assert.Equal(["desktop_audio"], onlyDesk.Select(i => i.Category).Distinct().ToArray());

        // Only Mic missing
        var onlyMic = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(), sources, [outputs[0]], links);
        Assert.Equal(["mic_audio"], onlyMic.Select(i => i.Category).Distinct().ToArray());

        // OBS internal mute on mic
        var micMuted = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(micMuted: true), sources, outputs, links);
        Assert.Equal(["mic_audio"], micMuted.Select(i => i.Category).Distinct().ToArray());

        // OBS volume 0 on desktop
        var deskZero = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(desktopVol: 0), sources, outputs, links);
        Assert.Equal(["desktop_audio"], deskZero.Select(i => i.Category).Distinct().ToArray());

        // Track 1 disabled on mic
        var micOffTrack = ObsAudioHealthEvaluator.EvaluateHealth(
            true,
            true,
            CreateHealthyWs(micTracks: new Dictionary<int, bool> { [1] = false, [2] = true }),
            sources,
            outputs,
            links,
            recTracks: new HashSet<int> { 1 });
        Assert.Equal(["mic_audio"], micOffTrack.Select(i => i.Category).Distinct().ToArray());

        // Replay buffer stopped
        var rbStopped = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(replayActive: false), sources, outputs, links);
        Assert.Equal(["replay_buffer"], rbStopped.Select(i => i.Category).Distinct().ToArray());

        // Physical mic unlinked from EasyEffects
        var noMicLinks = ObsAudioHealthEvaluator.ParsePwLinks("easyeffects_sink:monitor_FL\n  |-> OBS:input_FL\n");
        var unlinked = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(), sources, outputs, noMicLinks);
        Assert.Equal(["mic_audio"], unlinked.Select(i => i.Category).Distinct().ToArray());

        // Physical mic muted
        var mutedSources = new Dictionary<string, PactlSourceInfo>(sources)
        {
            ["alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback"] =
                sources["alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback"] with { Muted = true }
        };
        var physMuted = ObsAudioHealthEvaluator.EvaluateHealth(true, true, CreateHealthyWs(), mutedSources, outputs, links);
        Assert.Equal(["mic_audio"], physMuted.Select(i => i.Category).Distinct().ToArray());

        // WebSocket unavailable fallback
        Assert.Empty(ObsAudioHealthEvaluator.EvaluateHealth(true, true, null, sources, outputs, links));
        var wsFallbackLost = ObsAudioHealthEvaluator.EvaluateHealth(true, true, null, sources, [], links);
        Assert.Equal(["desktop_audio", "mic_audio"], wsFallbackLost.Select(i => i.Category).Distinct().OrderBy(c => c).ToArray());

        // Windows mode ignores PulseAudio/PipeWire maps
        Assert.Empty(ObsAudioHealthEvaluator.EvaluateHealth(true, false, CreateHealthyWs(), new Dictionary<string, PactlSourceInfo>(), [], new Dictionary<string, HashSet<string>>()));
        var winMuted = ObsAudioHealthEvaluator.EvaluateHealth(true, false, CreateHealthyWs(micMuted: true), new Dictionary<string, PactlSourceInfo>(), [], new Dictionary<string, HashSet<string>>());
        Assert.Equal(["mic_audio"], winMuted.Select(i => i.Category).Distinct().ToArray());
    }

    [Fact]
    public void ParsePactlSourcesAndEvaluateHealth_DetectsUnpluggedFallbackAnalogMicPort()
    {
        const string sourcesWithPorts = """
            Source #53
            	State: IDLE
            	Name: alsa_input.pci-0000_0f_00.6.analog-stereo
            	Mute: no
            	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
            	Ports:
            		analog-input-front-mic: Front Microphone (type: Mic, priority: 8500, availability group: Legacy 1, not available)
            		analog-input-rear-mic: Rear Microphone (type: Mic, priority: 8200, availability group: Legacy 2, not available)
            	Active Port: analog-input-front-mic
            Source #68
            	State: RUNNING
            	Name: easyeffects_sink.monitor
            	Mute: no
            	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
            Source #69
            	State: RUNNING
            	Name: easyeffects_source
            	Mute: no
            	Volume: front-left: 65536 / 100% / 0.00 dB,   front-right: 65536 / 100% / 0.00 dB
            Source #885
            	State: RUNNING
            	Name: alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback
            	Mute: no
            	Volume: mono: 65536 / 100% / 0.00 dB
            	Ports:
            		analog-input-mic: Microphone (type: Mic, priority: 8700, availability unknown)
            	Active Port: analog-input-mic
            """;

        var sources = ObsAudioHealthEvaluator.ParsePactlSources(sourcesWithPorts);
        Assert.True(sources["alsa_input.pci-0000_0f_00.6.analog-stereo"].ActivePortUnavailable);
        Assert.False(sources["alsa_input.usb-MV-SILICON_fifine_Microphone_20190808-00.mono-fallback"].ActivePortUnavailable);
        Assert.False(sources["easyeffects_source"].ActivePortUnavailable);

        var outputs = ObsAudioHealthEvaluator.ParsePactlSourceOutputs(SampleOutputs);
        var fallbackLinks = ObsAudioHealthEvaluator.ParsePwLinks("""
            alsa_input.pci-0000_0f_00.6.analog-stereo:capture_FL
              |-> ee_sie_rnnoise:input_FL
            alsa_input.pci-0000_0f_00.6.analog-stereo:capture_FR
              |-> ee_sie_rnnoise:input_FR
            """);

        var fallbackIssues = ObsAudioHealthEvaluator.EvaluateHealth(
            true, true, CreateHealthyWs(), sources, outputs, fallbackLinks);
        Assert.Contains(fallbackIssues, i => i.Category == "mic_audio");

        // Direct mic source with unavailable active port
        var directWs = new ObsWsState(
            ReplayActive: true,
            Desktop1: new ObsInputState("Desktop Audio", "easyeffects_sink.monitor", false, 1.0, new Dictionary<int, bool> { [1] = true }),
            Mic1: new ObsInputState("Mic/Aux", "alsa_input.pci-0000_0f_00.6.analog-stereo", false, 1.0, new Dictionary<int, bool> { [1] = true }));
        var directIssues = ObsAudioHealthEvaluator.EvaluateHealth(
            true, true, directWs, sources, [], new Dictionary<string, HashSet<string>>());
        Assert.Contains(directIssues, i => i.Category == "mic_audio" && i.Summary.Contains("kihúzott"));
    }

    [Fact]
    public void ObsAlertTracker_DebouncesPromptsDismissesAndRecovers()
    {
        var t0 = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var tracker = new ObsAlertTracker();

        var stopped = new[] { new ObsHealthIssue("obs_stopped", "stopped") };
        var micIssue = new[] { new ObsHealthIssue("mic_audio", "mic lost") };
        var bothIssues = new[] { new ObsHealthIssue("mic_audio", "mic lost"), new ObsHealthIssue("desktop_audio", "desk lost") };

        // Never saw OBS -> no alert
        Assert.False(tracker.Process(stopped, t0).ShouldNotify);
        Assert.False(tracker.Process(stopped, t0.AddSeconds(10)).ShouldNotify);

        // Seen healthy
        Assert.False(tracker.Process([], t0.AddSeconds(20)).ShouldNotify);

        // First mic failure debounced
        Assert.False(tracker.Process(micIssue, t0.AddSeconds(30)).ShouldNotify);

        // Second mic failure alerts + prompts restart
        var first = tracker.Process(micIssue, t0.AddSeconds(40));
        Assert.True(first.ShouldNotify);
        Assert.True(first.ShouldPromptRestart);
        Assert.Contains("mikrofont", first.Title);

        // Dismiss dialog -> cooldown suppresses repeat dialog for 10 min
        tracker.RecordRestartDismissed(t0.AddSeconds(45));
        Assert.False(tracker.Process(micIssue, t0.AddSeconds(100)).ShouldNotify);

        // After 5 min notification repeats, dialog still suppressed within 10 min
        var repeatNoDialog = tracker.Process(micIssue, t0.AddMinutes(6));
        Assert.True(repeatNoDialog.ShouldNotify);
        Assert.False(repeatNoDialog.ShouldPromptRestart);

        // Problem expands -> notifies and prompts immediately
        var expanded = tracker.Process(bothIssues, t0.AddMinutes(7));
        Assert.True(expanded.ShouldNotify);
        Assert.True(expanded.ShouldPromptRestart);
        Assert.Contains("rendszerhangot és a mikrofont", expanded.Title);

        // Recovery clears state
        var recovery = tracker.Process([], t0.AddMinutes(8));
        Assert.True(recovery.ShouldNotify);
        Assert.True(recovery.IsRecovery);
        Assert.False(recovery.ShouldPromptRestart);

        // OBS stops after having been seen running -> alerts ONCE after 2 checks
        Assert.False(tracker.Process(stopped, t0.AddMinutes(9)).ShouldNotify);
        var stoppedAlert = tracker.Process(stopped, t0.AddMinutes(9).AddSeconds(10));
        Assert.True(stoppedAlert.ShouldNotify);
        Assert.True(stoppedAlert.ShouldPromptRestart);
        Assert.False(tracker.Process(stopped, t0.AddMinutes(20)).ShouldNotify);
    }

    [Fact]
    public void ObsClipSorterEngine_RaisesClipSortedEvent()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"klipper-sort-evt-{Guid.NewGuid():N}");
        var incoming = Path.Combine(tempRoot, "Incoming");
        var output = Path.Combine(tempRoot, "Output");
        Directory.CreateDirectory(incoming);
        Directory.CreateDirectory(output);

        try
        {
            var engine = new ObsClipSorterEngine(
                new FakeWindowDetector(),
                GameMatcherIndex.FromEntries([]),
                NullLogger.Instance,
                quietWindow: TimeSpan.Zero);

            string? sortedPath = null;
            engine.ClipSorted += path => sortedPath = path;

            engine.Configure(enabled: true, incoming, output, processExistingImmediately: false);
            var clipFile = Path.Combine(incoming, "clip.mp4");
            File.WriteAllBytes(clipFile, [1, 2, 3, 4]);

            var now = DateTimeOffset.UtcNow;
            engine.Tick(now);
            engine.Tick(now.AddSeconds(2));

            Assert.NotNull(sortedPath);
            Assert.True(File.Exists(sortedPath));
            Assert.Equal("clip.mp4", Path.GetFileName(sortedPath));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class FakeWindowDetector : IActiveWindowDetector
    {
        public WindowContext GetActiveWindow() => new("opera", "Opera", "Test");
        public bool IsFilmPlayerActive(WindowContext activeWindow) => false;
    }
}
