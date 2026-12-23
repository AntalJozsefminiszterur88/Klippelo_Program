using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Klipper.Infrastructure.ObsHealth;

public static partial class ObsAudioHealthEvaluator
{
    public const string DefaultDesktopInput = "Desktop Audio";
    public const string DefaultDesktopSource = "easyeffects_sink.monitor";
    public const string DefaultMicInput = "Mic/Aux";
    public const string DefaultMicSource = "easyeffects_source";
    public const double SilentDbThreshold = -90.0;

    public static string? FindObsConfigDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            var candidate = Path.Combine(appData, "obs-studio");
            return Directory.Exists(candidate) ? candidate : null;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
        {
            var candidate = Path.Combine(home, "Library", "Application Support", "obs-studio");
            return Directory.Exists(candidate) ? candidate : null;
        }

        string[] candidates =
        [
            Path.Combine(home, ".var", "app", "com.obsproject.Studio", "config", "obs-studio"),
            Path.Combine(home, ".config", "obs-studio"),
        ];

        foreach (var candidate in candidates)
        {
            var wsConfig = Path.Combine(candidate, "plugin_config", "obs-websocket", "config.json");
            if (File.Exists(wsConfig))
            {
                return candidate;
            }
        }

        return candidates.FirstOrDefault(Directory.Exists);
    }

    public static (bool Enabled, int Port, bool AuthRequired, string Password)? TryReadObsWebSocketConfig(string? obsConfigDir)
    {
        if (string.IsNullOrWhiteSpace(obsConfigDir))
        {
            return null;
        }

        var path = Path.Combine(obsConfigDir, "plugin_config", "obs-websocket", "config.json");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var enabled = root.TryGetProperty("server_enabled", out var enabledProp) && enabledProp.GetBoolean();
            var port = root.TryGetProperty("server_port", out var portProp) ? portProp.GetInt32() : 4455;
            var authRequired = root.TryGetProperty("auth_required", out var authProp) && authProp.GetBoolean();
            var password = root.TryGetProperty("server_password", out var pwProp) ? (pwProp.GetString() ?? string.Empty) : string.Empty;
            return (enabled, port, authRequired, password);
        }
        catch
        {
            return null;
        }
    }

    public static HashSet<int> ReadObsRecordingTracks(string? obsConfigDir)
    {
        var defaultTracks = new HashSet<int> { 1 };
        if (string.IsNullOrWhiteSpace(obsConfigDir) || !Directory.Exists(obsConfigDir))
        {
            return defaultTracks;
        }

        try
        {
            var profilesDir = Path.Combine(obsConfigDir, "basic", "profiles");
            if (!Directory.Exists(profilesDir))
            {
                return defaultTracks;
            }

            string? profileDirName = null;
            var globalIni = Path.Combine(obsConfigDir, "global.ini");
            if (File.Exists(globalIni))
            {
                var globalData = ParseSimpleIni(File.ReadAllText(globalIni));
                if (globalData.TryGetValue("Basic", out var basicSection)
                    && basicSection.TryGetValue("ProfileDir", out var dirValue)
                    && !string.IsNullOrWhiteSpace(dirValue))
                {
                    profileDirName = dirValue.Trim();
                }
            }

            string? basicIniPath = null;
            if (!string.IsNullOrWhiteSpace(profileDirName))
            {
                var candidate = Path.Combine(profilesDir, profileDirName, "basic.ini");
                if (File.Exists(candidate))
                {
                    basicIniPath = candidate;
                }
            }

            if (basicIniPath is null)
            {
                basicIniPath = Directory.EnumerateDirectories(profilesDir)
                    .Select(dir => Path.Combine(dir, "basic.ini"))
                    .FirstOrDefault(File.Exists);
            }

            if (basicIniPath is null)
            {
                return defaultTracks;
            }

            var data = ParseSimpleIni(File.ReadAllText(basicIniPath));
            var mode = data.TryGetValue("Output", out var outSection) && outSection.TryGetValue("Mode", out var modeVal)
                ? modeVal.Trim()
                : "Simple";
            var sectionName = string.Equals(mode, "Advanced", StringComparison.OrdinalIgnoreCase)
                ? "AdvOut"
                : "SimpleOutput";

            if (!data.TryGetValue(sectionName, out var recSection)
                || !recSection.TryGetValue("RecTracks", out var rawMask)
                || !int.TryParse(rawMask.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var mask))
            {
                return defaultTracks;
            }

            var tracks = new HashSet<int>();
            for (var bit = 0; bit < 6; bit++)
            {
                if ((mask & (1 << bit)) != 0)
                {
                    tracks.Add(bit + 1);
                }
            }

            return tracks.Count > 0 ? tracks : defaultTracks;
        }
        catch
        {
            return defaultTracks;
        }
    }

    public static Dictionary<string, PactlSourceInfo> ParsePactlSources(string text)
    {
        var result = new Dictionary<string, PactlSourceInfo>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var block in SourceBlockSplitRegex().Split(text))
        {
            var idMatch = SourceHeaderRegex().Match(block);
            if (!idMatch.Success)
            {
                continue;
            }

            var nameMatch = NameLineRegex().Match(block);
            if (!nameMatch.Success)
            {
                continue;
            }

            var stateMatch = StateLineRegex().Match(block);
            var muteMatch = MuteLineRegex().Match(block);
            var name = nameMatch.Groups[1].Value;

            result[name] = new PactlSourceInfo(
                Id: idMatch.Groups[1].Value,
                Name: name,
                State: stateMatch.Success ? stateMatch.Groups[1].Value.ToUpperInvariant() : "UNKNOWN",
                Muted: muteMatch.Success && string.Equals(muteMatch.Groups[1].Value, "yes", StringComparison.OrdinalIgnoreCase),
                MaxVolumePercent: ExtractMaxVolumePercent(block),
                ActivePortUnavailable: IsActivePortUnavailable(block));
        }

        return result;
    }

    public static List<PactlSourceOutputInfo> ParsePactlSourceOutputs(string text)
    {
        var result = new List<PactlSourceOutputInfo>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var block in SourceOutputBlockSplitRegex().Split(text))
        {
            var idMatch = SourceOutputHeaderRegex().Match(block);
            if (!idMatch.Success)
            {
                continue;
            }

            var sourceMatch = SourceIdLineRegex().Match(block);
            var corkMatch = CorkedLineRegex().Match(block);
            var muteMatch = MuteLineRegex().Match(block);
            var appMatch = AppNamePropRegex().Match(block);
            var mediaMatch = MediaNamePropRegex().Match(block);

            result.Add(new PactlSourceOutputInfo(
                Id: idMatch.Groups[1].Value,
                SourceId: sourceMatch.Success ? sourceMatch.Groups[1].Value : string.Empty,
                Corked: corkMatch.Success && string.Equals(corkMatch.Groups[1].Value, "yes", StringComparison.OrdinalIgnoreCase),
                Muted: muteMatch.Success && string.Equals(muteMatch.Groups[1].Value, "yes", StringComparison.OrdinalIgnoreCase),
                MaxVolumePercent: ExtractMaxVolumePercent(block),
                ApplicationName: appMatch.Success ? appMatch.Groups[1].Value : string.Empty,
                MediaName: mediaMatch.Success ? mediaMatch.Groups[1].Value : string.Empty));
        }

        return result;
    }

    public static List<PactlCardInfo> ParsePactlCards(string text)
    {
        var result = new List<PactlCardInfo>();
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        foreach (var block in CardBlockSplitRegex().Split(text))
        {
            var idMatch = CardHeaderRegex().Match(block);
            if (!idMatch.Success)
            {
                continue;
            }

            var nameMatch = NameLineRegex().Match(block);
            if (!nameMatch.Success)
            {
                continue;
            }

            var activeMatch = ActiveProfileRegex().Match(block);
            var profiles = new List<string>();
            var inProfiles = false;

            foreach (var rawLine in block.Split('\n'))
            {
                var line = rawLine.TrimEnd('\r');
                var trimmed = line.Trim();
                if (trimmed.Equals("Profiles:", StringComparison.OrdinalIgnoreCase))
                {
                    inProfiles = true;
                    continue;
                }

                if (inProfiles && trimmed.StartsWith("Active Profile:", StringComparison.OrdinalIgnoreCase))
                {
                    inProfiles = false;
                    break;
                }

                if (!inProfiles)
                {
                    continue;
                }

                var profMatch = ProfileEntryRegex().Match(line);
                if (profMatch.Success)
                {
                    var profileName = profMatch.Groups[1].Value;
                    var tail = profMatch.Groups[2].Value;
                    if (profileName.Contains("input:", StringComparison.OrdinalIgnoreCase)
                        && !tail.Contains("available: no", StringComparison.OrdinalIgnoreCase))
                    {
                        profiles.Add(profileName);
                    }
                }
            }

            result.Add(new PactlCardInfo(
                Id: idMatch.Groups[1].Value,
                Name: nameMatch.Groups[1].Value,
                ActiveProfile: activeMatch.Success ? activeMatch.Groups[1].Value : string.Empty,
                AvailableInputProfiles: profiles));
        }

        return result;
    }

    public static Dictionary<string, HashSet<string>> ParsePwLinks(string text)
    {
        var links = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return links;
        }

        string? currentPort = null;
        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (!char.IsWhiteSpace(line[0]))
            {
                currentPort = line.Trim();
                if (!links.ContainsKey(currentPort))
                {
                    links[currentPort] = new HashSet<string>(StringComparer.Ordinal);
                }

                continue;
            }

            if (currentPort is null)
            {
                continue;
            }

            var trimmed = line.Trim();
            if (trimmed.StartsWith("|->", StringComparison.Ordinal))
            {
                var target = trimmed[3..].Trim();
                if (!string.IsNullOrEmpty(target))
                {
                    GetOrCreateSet(links, currentPort).Add(target);
                }
            }
            else if (trimmed.StartsWith("|<-", StringComparison.Ordinal))
            {
                var src = trimmed[3..].Trim();
                if (!string.IsNullOrEmpty(src))
                {
                    GetOrCreateSet(links, src).Add(currentPort);
                }
            }
        }

        return links;
    }

    public static HashSet<string> FindEasyEffectsUpstreamMics(IReadOnlyDictionary<string, HashSet<string>> pwLinks)
    {
        var upstream = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (srcPort, targets) in pwLinks)
        {
            var srcNode = ExtractNodeName(srcPort);
            if (srcNode.EndsWith(".monitor", StringComparison.Ordinal)
                || srcNode.StartsWith("easyeffects_", StringComparison.Ordinal)
                || srcNode.StartsWith("ee_sie_", StringComparison.Ordinal)
                || srcNode.StartsWith("ee_soe_", StringComparison.Ordinal))
            {
                continue;
            }

            var isHardwareInput = srcNode.StartsWith("alsa_input.", StringComparison.Ordinal)
                || srcNode.StartsWith("bluez_input.", StringComparison.Ordinal)
                || srcNode.StartsWith("api.", StringComparison.Ordinal);
            if (!isHardwareInput)
            {
                continue;
            }

            foreach (var dstPort in targets)
            {
                var dstNode = ExtractNodeName(dstPort);
                if (dstNode.StartsWith("ee_sie_", StringComparison.Ordinal)
                    || string.Equals(dstNode, "easyeffects_source", StringComparison.Ordinal))
                {
                    upstream.Add(srcNode);
                    break;
                }
            }
        }

        return upstream;
    }

    public static List<(string CardName, string TargetProfile)> FindUsbMicCardsNeedingRecovery(
        IReadOnlyList<PactlCardInfo> cards,
        string pwLinkOutputsText,
        IReadOnlyDictionary<string, string>? rememberedProfiles = null)
    {
        var recovery = new List<(string CardName, string TargetProfile)>();

        foreach (var card in cards)
        {
            if (!card.Name.StartsWith("alsa_card.usb-", StringComparison.Ordinal))
            {
                continue;
            }

            string? targetProfile = null;
            if (card.ActiveProfile.Contains("input:", StringComparison.OrdinalIgnoreCase))
            {
                targetProfile = card.ActiveProfile;
            }
            else if (rememberedProfiles is not null
                     && rememberedProfiles.TryGetValue(card.Name, out var remembered)
                     && !string.IsNullOrWhiteSpace(remembered))
            {
                targetProfile = remembered;
            }

            if (string.IsNullOrWhiteSpace(targetProfile))
            {
                continue;
            }

            var nodePrefix = "alsa_input." + card.Name["alsa_card.".Length..] + ".";
            if (!pwLinkOutputsText.Contains(nodePrefix, StringComparison.Ordinal))
            {
                recovery.Add((card.Name, targetProfile));
            }
        }

        return recovery;
    }

    public static (bool? IsSilent, double? MaxDb) ParseVolumedetect(string ffmpegStderr)
    {
        if (string.IsNullOrWhiteSpace(ffmpegStderr))
        {
            return (null, null);
        }

        if (ffmpegStderr.Contains("matches no streams", StringComparison.OrdinalIgnoreCase))
        {
            return (true, null);
        }

        var match = MaxVolumeRegex().Match(ffmpegStderr);
        if (!match.Success)
        {
            return (null, null);
        }

        if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var maxDb))
        {
            return (null, null);
        }

        return (maxDb <= SilentDbThreshold, maxDb);
    }

    public static List<ObsHealthIssue> EvaluateHealth(
        bool obsRunning,
        bool isLinux,
        ObsWsState? obsWs,
        IReadOnlyDictionary<string, PactlSourceInfo> sources,
        IReadOnlyList<PactlSourceOutputInfo> sourceOutputs,
        IReadOnlyDictionary<string, HashSet<string>> pwLinks,
        string defaultSink = "",
        string defaultSource = "",
        IReadOnlySet<int>? recTracks = null)
    {
        if (!obsRunning)
        {
            return [new ObsHealthIssue("obs_stopped", "Az OBS nem fut a háttérben (nem készül klipp)")];
        }

        var tracks = recTracks is { Count: > 0 } ? recTracks : new HashSet<int> { 1 };
        var wsAvailable = obsWs is not null;
        var issues = new List<ObsHealthIssue>();

        if (obsWs is { ReplayActive: false })
        {
            issues.Add(new ObsHealthIssue("replay_buffer", "Az OBS Replay Buffer nem aktív (nem készül klipp)"));
        }

        var desktopDefault = !string.IsNullOrWhiteSpace(defaultSink) ? $"{defaultSink}.monitor" : string.Empty;
        var fallbackDesktop = sources.ContainsKey(DefaultDesktopSource) || string.IsNullOrWhiteSpace(desktopDefault)
            ? DefaultDesktopSource
            : desktopDefault;
        CheckObsChannel(
            issues: issues,
            isLinux: isLinux,
            category: "desktop_audio",
            label: "Rendszerhang",
            accusativeLabel: "rendszerhangot",
            dativeLabel: "Rendszerhanghoz",
            defaultInputName: DefaultDesktopInput,
            fallbackSourceName: fallbackDesktop,
            wsInput: obsWs?.Desktop1,
            wsAvailable: wsAvailable,
            resolveDefaultSource: desktopDefault,
            sources: sources,
            sourceOutputs: sourceOutputs,
            recTracks: tracks);

        var fallbackMic = sources.ContainsKey(DefaultMicSource) || string.IsNullOrWhiteSpace(defaultSource)
            ? DefaultMicSource
            : defaultSource;
        var expectedMicSource = CheckObsChannel(
            issues: issues,
            isLinux: isLinux,
            category: "mic_audio",
            label: "Mikrofon",
            accusativeLabel: "mikrofont",
            dativeLabel: "Mikrofonhoz",
            defaultInputName: DefaultMicInput,
            fallbackSourceName: fallbackMic,
            wsInput: obsWs?.Mic1,
            wsAvailable: wsAvailable,
            resolveDefaultSource: defaultSource,
            sources: sources,
            sourceOutputs: sourceOutputs,
            recTracks: tracks);

        if (isLinux
            && string.Equals(expectedMicSource, DefaultMicSource, StringComparison.Ordinal)
            && pwLinks.Count > 0)
        {
            var upstreamMics = FindEasyEffectsUpstreamMics(pwLinks);
            if (upstreamMics.Count == 0)
            {
                issues.Add(new ObsHealthIssue(
                    "mic_audio",
                    "Nincs fizikai mikrofon csatlakoztatva az EasyEffects bemenetére (mikrofon kiesett?)"));
            }
            else
            {
                var knownMics = upstreamMics
                    .Where(sources.ContainsKey)
                    .Select(name => sources[name])
                    .ToList();
                if (knownMics.Count > 0 && knownMics.All(m => m.ActivePortUnavailable))
                {
                    issues.Add(new ObsHealthIssue(
                        "mic_audio",
                        "Az EasyEffects üres/kihúzott mikrofonbemenetre váltott át (nincs csatlakoztatott fizikai mikrofon)"));
                }
                else if (knownMics.Count > 0 && knownMics.All(m => m.Muted || m.MaxVolumePercent == 0))
                {
                    issues.Add(new ObsHealthIssue(
                        "mic_audio",
                        "A fizikai mikrofon le van némítva a rendszerben"));
                }
            }
        }

        return issues;
    }

    public static string ComposeAlertTitle(IReadOnlySet<string> categories)
    {
        var hasDesktop = categories.Contains("desktop_audio");
        var hasMic = categories.Contains("mic_audio");
        var hasReplay = categories.Contains("replay_buffer");

        if (hasDesktop && hasMic)
        {
            return "FIGYELEM: az OBS nem veszi a rendszerhangot és a mikrofont";
        }

        if (hasDesktop)
        {
            return "FIGYELEM: az OBS nem veszi a rendszerhangot";
        }

        if (hasMic)
        {
            return "FIGYELEM: az OBS nem veszi a mikrofont";
        }

        if (hasReplay)
        {
            return "FIGYELEM: az OBS Replay Buffer leállt";
        }

        return "FIGYELEM: OBS hang/klippelési hiba";
    }

    public static string ComposeAlertBody(IReadOnlyList<ObsHealthIssue> issues)
    {
        var lines = issues.Select(issue => $"• {issue.Summary}").ToList();
        lines.Add("Ellenőrizd az OBS hangmérőit és a hangforrásokat; az OBS újraindítása általában megoldja.");
        return string.Join('\n', lines);
    }

    private static string CheckObsChannel(
        List<ObsHealthIssue> issues,
        bool isLinux,
        string category,
        string label,
        string accusativeLabel,
        string dativeLabel,
        string defaultInputName,
        string fallbackSourceName,
        ObsInputState? wsInput,
        bool wsAvailable,
        string resolveDefaultSource,
        IReadOnlyDictionary<string, PactlSourceInfo> sources,
        IReadOnlyList<PactlSourceOutputInfo> sourceOutputs,
        IReadOnlySet<int> recTracks)
    {
        var inputName = defaultInputName;
        var expectedSource = fallbackSourceName;

        if (wsAvailable)
        {
            if (wsInput is null)
            {
                issues.Add(new ObsHealthIssue(category, $"{label} ({defaultInputName}) nincs beállítva az OBS-ben"));
                return expectedSource;
            }

            inputName = string.IsNullOrWhiteSpace(wsInput.Name) ? defaultInputName : wsInput.Name;

            if (wsInput.Muted)
            {
                issues.Add(new ObsHealthIssue(category, $"{label} le van némítva az OBS-ben"));
            }

            if (wsInput.VolumeMul <= 0.001)
            {
                issues.Add(new ObsHealthIssue(category, $"{label} hangereje 0% az OBS-ben"));
            }

            if (wsInput.AudioTracks.Count > 0 && !recTracks.Any(t => wsInput.AudioTracks.TryGetValue(t, out var on) && on))
            {
                var trackList = string.Join(", ", recTracks.OrderBy(t => t).Select(t => $"Track {t}"));
                issues.Add(new ObsHealthIssue(category, $"{label} nincs bekapcsolva az aktív felvételi hangsávon ({trackList})"));
            }

            var devId = (wsInput.DeviceId ?? string.Empty).Trim();
            if (string.IsNullOrEmpty(devId))
            {
                issues.Add(new ObsHealthIssue(category, $"{dativeLabel} nincs eszköz rendelve az OBS-ben"));
                expectedSource = string.Empty;
            }
            else if (string.Equals(devId, "default", StringComparison.OrdinalIgnoreCase))
            {
                expectedSource = resolveDefaultSource;
            }
            else
            {
                expectedSource = devId;
            }
        }

        if (!isLinux || string.IsNullOrWhiteSpace(expectedSource))
        {
            return expectedSource;
        }

        if (!sources.TryGetValue(expectedSource, out var src))
        {
            issues.Add(new ObsHealthIssue(category, $"{label} forrása ({expectedSource}) nem létezik (az EasyEffects leállt?)"));
            return expectedSource;
        }

        if (src.Muted || src.MaxVolumePercent == 0)
        {
            issues.Add(new ObsHealthIssue(category, $"{label} forrása ({expectedSource}) le van némítva a rendszerben"));
        }

        if (string.Equals(category, "mic_audio", StringComparison.Ordinal) && src.ActivePortUnavailable)
        {
            issues.Add(new ObsHealthIssue(
                category,
                $"A mikrofon bemeneten nincs csatlakoztatva eszköz ({src.Name} — kihúzott mikrofon?)"));
        }

        var healthyLink = sourceOutputs.Any(outItem =>
            string.Equals(outItem.ApplicationName, "OBS", StringComparison.Ordinal)
            && string.Equals(outItem.MediaName, inputName, StringComparison.Ordinal)
            && string.Equals(outItem.SourceId, src.Id, StringComparison.Ordinal)
            && !outItem.Corked
            && !outItem.Muted
            && outItem.MaxVolumePercent > 0);

        if (!healthyLink)
        {
            issues.Add(new ObsHealthIssue(
                category,
                $"Az OBS nem veszi a {accusativeLabel} ({inputName} -> {expectedSource} kapcsolat megszakadt vagy némított)"));
        }

        return expectedSource;
    }

    private static string ExtractNodeName(string port)
    {
        var colon = port.LastIndexOf(':');
        return colon > 0 ? port[..colon] : port;
    }

    private static HashSet<string> GetOrCreateSet(Dictionary<string, HashSet<string>> map, string key)
    {
        if (!map.TryGetValue(key, out var set))
        {
            set = new HashSet<string>(StringComparer.Ordinal);
            map[key] = set;
        }

        return set;
    }

    private static bool IsActivePortUnavailable(string block)
    {
        var activePortMatch = ActivePortRegex().Match(block);
        if (!activePortMatch.Success)
        {
            return false;
        }

        var activePort = activePortMatch.Groups[1].Value;
        var inPorts = false;
        foreach (var rawLine in block.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            var trimmed = line.Trim();
            if (trimmed.Equals("Ports:", StringComparison.OrdinalIgnoreCase))
            {
                inPorts = true;
                continue;
            }

            if (inPorts && trimmed.StartsWith("Active Port:", StringComparison.OrdinalIgnoreCase))
            {
                break;
            }

            if (!inPorts)
            {
                continue;
            }

            if (trimmed.StartsWith(activePort + ":", StringComparison.Ordinal))
            {
                return trimmed.Contains("not available", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }

    private static int ExtractMaxVolumePercent(string block)
    {
        var volMatch = VolumeLineRegex().Match(block);
        if (!volMatch.Success)
        {
            return 100;
        }

        var matches = PercentRegex().Matches(volMatch.Groups[1].Value);
        if (matches.Count == 0)
        {
            return 100;
        }

        var max = 0;
        foreach (Match match in matches)
        {
            if (int.TryParse(match.Groups[1].Value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var pct)
                && pct > max)
            {
                max = pct;
            }
        }

        return max;
    }

    private static Dictionary<string, Dictionary<string, string>> ParseSimpleIni(string content)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string>? current = null;

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#') || line.StartsWith(';'))
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var section = line[1..^1].Trim();
                if (!result.TryGetValue(section, out current))
                {
                    current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    result[section] = current;
                }

                continue;
            }

            if (current is null)
            {
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq > 0)
            {
                var key = line[..eq].Trim();
                var value = line[(eq + 1)..].Trim();
                current[key] = value;
            }
        }

        return result;
    }

    [GeneratedRegex(@"(?=^Source #\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SourceBlockSplitRegex();

    [GeneratedRegex(@"^Source #(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex SourceHeaderRegex();

    [GeneratedRegex(@"(?=^Source Output #\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SourceOutputBlockSplitRegex();

    [GeneratedRegex(@"^Source Output #(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex SourceOutputHeaderRegex();

    [GeneratedRegex(@"(?=^Card #\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex CardBlockSplitRegex();

    [GeneratedRegex(@"^Card #(\d+)", RegexOptions.CultureInvariant)]
    private static partial Regex CardHeaderRegex();

    [GeneratedRegex(@"^\s*Name:\s*(\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex NameLineRegex();

    [GeneratedRegex(@"^\s*State:\s*(\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex StateLineRegex();

    [GeneratedRegex(@"^\s*Source:\s*(\d+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex SourceIdLineRegex();

    [GeneratedRegex(@"^\s*Corked:\s*(yes|no)", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CorkedLineRegex();

    [GeneratedRegex(@"^\s*Mute:\s*(yes|no)", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MuteLineRegex();

    [GeneratedRegex(@"^\s*Volume:\s*(.+)$", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex VolumeLineRegex();

    [GeneratedRegex(@"(\d+)\s*%", RegexOptions.CultureInvariant)]
    private static partial Regex PercentRegex();

    [GeneratedRegex(@"^\s*application\.name\s*=\s*""([^""]*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex AppNamePropRegex();

    [GeneratedRegex(@"^\s*media\.name\s*=\s*""([^""]*)""", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex MediaNamePropRegex();

    [GeneratedRegex(@"^\s*Active Profile:\s*(\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ActiveProfileRegex();

    [GeneratedRegex(@"^\s*Active Port:\s*(\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex ActivePortRegex();

    [GeneratedRegex(@"^\s+([^\s:]+:[^\s:]+):\s*(.+)$", RegexOptions.CultureInvariant)]
    private static partial Regex ProfileEntryRegex();

    [GeneratedRegex(@"max_volume:\s*(-?\d+(?:\.\d+)?)\s*dB", RegexOptions.CultureInvariant)]
    private static partial Regex MaxVolumeRegex();
}

public sealed class ObsAlertTracker
{
    private static readonly ObsAlertDecision NoAction = new(false, "normal", string.Empty, string.Empty, false, false);

    private readonly int requiredFailures;
    private readonly TimeSpan repeatNotificationInterval;
    private readonly TimeSpan restartDialogCooldown;
    private readonly object gate = new();

    private bool everSawObs;
    private int obsMissingStreak;
    private bool notifiedObsStopped;
    private int failStreak;
    private HashSet<string> alertedCategories = new(StringComparer.Ordinal);
    private DateTimeOffset lastNotificationUtc = DateTimeOffset.MinValue;
    private DateTimeOffset lastRestartDialogUtc = DateTimeOffset.MinValue;
    private DateTimeOffset lastDismissedUtc = DateTimeOffset.MinValue;

    public ObsAlertTracker(
        int requiredFailures = 2,
        TimeSpan? repeatNotificationInterval = null,
        TimeSpan? restartDialogCooldown = null)
    {
        this.requiredFailures = Math.Max(1, requiredFailures);
        this.repeatNotificationInterval = repeatNotificationInterval ?? TimeSpan.FromMinutes(5);
        this.restartDialogCooldown = restartDialogCooldown ?? TimeSpan.FromMinutes(10);
    }

    public void RecordRestartDismissed(DateTimeOffset nowUtc)
    {
        lock (gate)
        {
            lastDismissedUtc = nowUtc;
        }
    }

    public void RecordRestartAttempted(DateTimeOffset nowUtc)
    {
        lock (gate)
        {
            failStreak = 0;
            obsMissingStreak = 0;
            lastRestartDialogUtc = nowUtc;
        }
    }

    public bool CanPromptDialog(DateTimeOffset nowUtc, bool forceOnExpansion = false)
    {
        lock (gate)
        {
            if (forceOnExpansion)
            {
                return true;
            }

            if (lastDismissedUtc != DateTimeOffset.MinValue && nowUtc - lastDismissedUtc < restartDialogCooldown)
            {
                return false;
            }

            if (lastRestartDialogUtc != DateTimeOffset.MinValue && nowUtc - lastRestartDialogUtc < restartDialogCooldown)
            {
                return false;
            }

            return true;
        }
    }

    public ObsAlertDecision Process(IReadOnlyList<ObsHealthIssue> issues, DateTimeOffset nowUtc)
    {
        lock (gate)
        {
            var isObsStopped = issues.Any(i => string.Equals(i.Category, "obs_stopped", StringComparison.Ordinal));
            if (isObsStopped)
            {
                failStreak = 0;
                alertedCategories.Clear();

                if (everSawObs)
                {
                    obsMissingStreak++;
                    if (obsMissingStreak >= requiredFailures && !notifiedObsStopped)
                    {
                        notifiedObsStopped = true;
                        lastNotificationUtc = nowUtc;
                        var canPrompt = lastDismissedUtc == DateTimeOffset.MinValue
                            || nowUtc - lastDismissedUtc >= restartDialogCooldown;
                        if (canPrompt)
                        {
                            lastRestartDialogUtc = nowUtc;
                        }

                        return new ObsAlertDecision(
                            ShouldNotify: true,
                            Urgency: "critical",
                            Title: "FIGYELEM: az OBS leállt",
                            Body: "Az OBS már nem fut a háttérben, így nem készül klipp.",
                            ShouldPromptRestart: canPrompt,
                            IsRecovery: false);
                    }
                }

                return NoAction;
            }

            var wasObsStoppedNotified = notifiedObsStopped;
            everSawObs = true;
            obsMissingStreak = 0;
            notifiedObsStopped = false;

            if (issues.Count == 0)
            {
                failStreak = 0;
                if (alertedCategories.Count > 0 || wasObsStoppedNotified)
                {
                    alertedCategories.Clear();
                    lastDismissedUtc = DateTimeOffset.MinValue;
                    lastRestartDialogUtc = DateTimeOffset.MinValue;
                    return new ObsAlertDecision(
                        ShouldNotify: true,
                        Urgency: "normal",
                        Title: "OBS: a hangrögzítés helyreállt",
                        Body: "Az OBS újra megfelelően veszi a rendszerhangot és a mikrofont (Replay Buffer aktív).",
                        ShouldPromptRestart: false,
                        IsRecovery: true);
                }

                return NoAction;
            }

            failStreak++;
            if (failStreak < requiredFailures)
            {
                return NoAction;
            }

            var categories = issues.Select(i => i.Category).ToHashSet(StringComparer.Ordinal);
            var expanded = categories.Except(alertedCategories, StringComparer.Ordinal).Any();
            var firstAlert = alertedCategories.Count == 0;
            var repeatDue = lastNotificationUtc == DateTimeOffset.MinValue
                || nowUtc - lastNotificationUtc >= repeatNotificationInterval;

            if (!firstAlert && !expanded && !repeatDue)
            {
                return NoAction;
            }

            var dismissedRecently = lastDismissedUtc != DateTimeOffset.MinValue
                && nowUtc - lastDismissedUtc < restartDialogCooldown;
            var dialogRecently = lastRestartDialogUtc != DateTimeOffset.MinValue
                && nowUtc - lastRestartDialogUtc < restartDialogCooldown;

            var shouldPrompt = firstAlert || expanded || (!dismissedRecently && !dialogRecently);

            alertedCategories = categories;
            lastNotificationUtc = nowUtc;
            if (shouldPrompt)
            {
                lastRestartDialogUtc = nowUtc;
            }

            return new ObsAlertDecision(
                ShouldNotify: true,
                Urgency: "critical",
                Title: ObsAudioHealthEvaluator.ComposeAlertTitle(categories),
                Body: ObsAudioHealthEvaluator.ComposeAlertBody(issues),
                ShouldPromptRestart: shouldPrompt,
                IsRecovery: false);
        }
    }
}
