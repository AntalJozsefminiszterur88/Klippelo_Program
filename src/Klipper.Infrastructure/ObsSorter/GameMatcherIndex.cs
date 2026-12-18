using System.Text.Json;
using System.Text.RegularExpressions;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.ObsSorter;

public sealed partial class GameMatcherIndex
{
    private static readonly Dictionary<string, string> RomanNumerals = new(StringComparer.OrdinalIgnoreCase)
    {
        ["i"] = "1",
        ["ii"] = "2",
        ["iii"] = "3",
        ["iv"] = "4",
        ["v"] = "5",
        ["vi"] = "6",
        ["vii"] = "7",
        ["viii"] = "8",
        ["ix"] = "9",
        ["x"] = "10",
    };

    private static readonly Regex[] IgnoredNamePatterns =
    [
        new(@"^Proton\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^Steam Linux Runtime\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
        new(@"^Steamworks Common Redistributables\b", RegexOptions.IgnoreCase | RegexOptions.Compiled),
    ];

    private static readonly (string Name, string[] Aliases)[] BuiltInManualGames =
    [
        ("Factorio", ["Factorio", "factorio", "factorio.exe"]),
        ("Voidtrain", ["Voidtrain", "VoidTrain-Win64", "VoidTrain-Win64-Shipping.exe", "steam_app_1159690"]),
        ("SCP: Secret Laboratory", ["SCPSL", "SCPSL.exe", "steam_app_700330", "SCP Secret Laboratory"]),
        ("Half Sword", ["Half Sword", "HalfswordUE5", "steam_app_2397300"]),
    ];

    private readonly IReadOnlyList<CompiledGameMatcher> matchers;

    private GameMatcherIndex(IReadOnlyList<CompiledGameMatcher> matchers)
    {
        this.matchers = matchers;
    }

    public int Count => matchers.Count;

    public static GameMatcherIndex LoadDefault(AppDataPaths? appDataPaths = null)
    {
        var libraryRoots = DiscoverSteamLibraryRoots();
        var customGamesPath = appDataPaths is null
            ? null
            : Path.Combine(appDataPaths.RootDirectory, "obs-sorter-games.json");
        return BuildFromRoots(libraryRoots, customGamesPath);
    }

    public static GameMatcherIndex BuildFromRoots(
        IEnumerable<string> steamLibraryRoots,
        string? customGamesJsonPath = null)
    {
        var store = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in steamLibraryRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var steamAppsDir = Directory.Exists(Path.Combine(root, "steamapps"))
                ? Path.Combine(root, "steamapps")
                : root;

            if (!Directory.Exists(steamAppsDir))
            {
                continue;
            }

            IEnumerable<string> manifests;
            try
            {
                manifests = Directory.EnumerateFiles(steamAppsDir, "appmanifest_*.acf")
                    .OrderBy(path => path, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                continue;
            }

            foreach (var manifest in manifests)
            {
                try
                {
                    var text = File.ReadAllText(manifest);
                    var name = GetAcfValue(text, "name");
                    var installDir = GetAcfValue(text, "installdir");
                    if (string.IsNullOrWhiteSpace(name) || IsIgnoredGame(name))
                    {
                        continue;
                    }

                    var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
                    foreach (var alias in BuildNameAliases(name))
                    {
                        aliases.Add(alias);
                    }

                    if (!string.IsNullOrWhiteSpace(installDir))
                    {
                        foreach (var alias in BuildNameAliases(installDir))
                        {
                            aliases.Add(alias);
                        }
                    }

                    var fileName = Path.GetFileNameWithoutExtension(manifest);
                    var appId = fileName.StartsWith("appmanifest_", StringComparison.OrdinalIgnoreCase)
                        ? fileName["appmanifest_".Length..]
                        : string.Empty;
                    if (!string.IsNullOrWhiteSpace(appId))
                    {
                        aliases.Add($"steam_app_{appId}");
                    }

                    AddGame(store, name, aliases);
                }
                catch
                {
                    // Skip unreadable manifests.
                }
            }
        }

        foreach (var (name, aliases) in BuiltInManualGames)
        {
            AddGame(store, name, aliases);
        }

        if (!string.IsNullOrWhiteSpace(customGamesJsonPath) && File.Exists(customGamesJsonPath))
        {
            LoadCustomGames(store, customGamesJsonPath);
        }

        return Compile(store);
    }

    public static GameMatcherIndex FromEntries(IEnumerable<(string Name, IEnumerable<string> Aliases)> entries)
    {
        var store = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, aliases) in entries)
        {
            AddGame(store, name, aliases);
        }

        return Compile(store);
    }

    public string? Match(WindowContext context)
    {
        var rawHaystack = context.MatchHaystack();
        if (string.IsNullOrWhiteSpace(rawHaystack))
        {
            return null;
        }

        var normalized = WindowContext.NormalizeText(rawHaystack);
        if (string.IsNullOrEmpty(normalized))
        {
            return null;
        }

        foreach (var matcher in matchers)
        {
            foreach (var pattern in matcher.Patterns)
            {
                if (pattern.IsMatch(normalized))
                {
                    return matcher.Name;
                }
            }
        }

        return null;
    }

    internal static IReadOnlyList<string> DiscoverSteamLibraryRoots()
    {
        var roots = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            var pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            foreach (var baseDir in new[] { pf86, pf }.Where(dir => !string.IsNullOrWhiteSpace(dir)))
            {
                candidates.Add(Path.Combine(baseDir, "Steam", "steamapps", "libraryfolders.vdf"));
                candidates.Add(Path.Combine(baseDir, "Steam", "config", "libraryfolders.vdf"));
                var directRoot = Path.Combine(baseDir, "Steam");
                if (Directory.Exists(Path.Combine(directRoot, "steamapps")))
                {
                    roots.Add(directRoot);
                }
            }
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrWhiteSpace(home))
            {
                candidates.Add(Path.Combine(home, ".local", "share", "Steam", "steamapps", "libraryfolders.vdf"));
                candidates.Add(Path.Combine(home, ".local", "share", "Steam", "config", "libraryfolders.vdf"));
                candidates.Add(Path.Combine(home, ".steam", "steam", "steamapps", "libraryfolders.vdf"));
                candidates.Add(Path.Combine(home, ".steam", "steam", "config", "libraryfolders.vdf"));
            }
        }

        foreach (var vdfPath in candidates)
        {
            foreach (var root in ParseLibraryFoldersVdf(vdfPath))
            {
                if (Directory.Exists(Path.Combine(root, "steamapps")))
                {
                    roots.Add(root);
                }
            }
        }

        return roots.OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    internal static IReadOnlyList<string> ParseLibraryFoldersVdf(string path)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        try
        {
            var text = File.ReadAllText(path);
            var results = new List<string>();
            foreach (Match match in VdfPathRegex().Matches(text))
            {
                var raw = match.Groups[1].Value.Replace(@"\\", @"\");
                if (!string.IsNullOrWhiteSpace(raw) && Directory.Exists(raw))
                {
                    results.Add(raw);
                }
            }

            return results;
        }
        catch
        {
            return [];
        }
    }

    private static GameMatcherIndex Compile(Dictionary<string, HashSet<string>> store)
    {
        var compiled = store
            .OrderBy(entry => entry.Key, StringComparer.OrdinalIgnoreCase)
            .Select(entry =>
            {
                var orderedAliases = entry.Value
                    .OrderByDescending(alias => alias.Length)
                    .ThenBy(alias => alias, StringComparer.OrdinalIgnoreCase);

                var patterns = new List<Regex>();
                foreach (var alias in orderedAliases)
                {
                    var normalized = WindowContext.NormalizeText(alias);
                    if (string.IsNullOrEmpty(normalized))
                    {
                        continue;
                    }

                    var compact = normalized.Replace(" ", string.Empty, StringComparison.Ordinal);
                    var body = compact.Length <= 3
                        ? Regex.Escape(normalized)
                        : string.Join(@"\s*", compact.Select(ch => Regex.Escape(ch.ToString())));

                    patterns.Add(new Regex($@"(?<![a-z0-9]){body}(?![a-z0-9])", RegexOptions.Compiled | RegexOptions.CultureInvariant));
                }

                return new CompiledGameMatcher(entry.Key, patterns);
            })
            .ToList();

        return new GameMatcherIndex(compiled);
    }

    private static void LoadCustomGames(Dictionary<string, HashSet<string>> store, string path)
    {
        try
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var array = doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement
                : doc.RootElement.TryGetProperty("manual_games", out var manual) && manual.ValueKind == JsonValueKind.Array
                    ? manual
                    : default;

            if (array.ValueKind != JsonValueKind.Array)
            {
                return;
            }

            foreach (var item in array.EnumerateArray())
            {
                var name = item.TryGetProperty("name", out var nameEl) ? nameEl.GetString()?.Trim() : null;
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var aliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { name };
                if (item.TryGetProperty("aliases", out var aliasesEl) && aliasesEl.ValueKind == JsonValueKind.Array)
                {
                    foreach (var aliasEl in aliasesEl.EnumerateArray())
                    {
                        var alias = aliasEl.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(alias))
                        {
                            aliases.Add(alias);
                        }
                    }
                }

                AddGame(store, name, aliases);
            }
        }
        catch
        {
            // Ignore malformed custom game file.
        }
    }

    private static void AddGame(Dictionary<string, HashSet<string>> store, string name, IEnumerable<string> aliases)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        if (!store.TryGetValue(name, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            store[name] = set;
        }

        foreach (var alias in aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias))
            {
                set.Add(alias);
            }
        }
    }

    private static IEnumerable<string> BuildNameAliases(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            yield break;
        }

        yield return text;

        var normalized = WindowContext.NormalizeText(text);
        if (string.IsNullOrEmpty(normalized))
        {
            yield break;
        }

        var words = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2)
        {
            var acronym = string.Concat(words.Select(word =>
                RomanNumerals.TryGetValue(word, out var digit) ? digit : word[0].ToString()));
            if (acronym.Length >= 3)
            {
                yield return acronym;
            }
        }

        if (words.Length > 3)
        {
            yield return string.Join(' ', words.Skip(words.Length - 3));
        }
    }

    private static string GetAcfValue(string text, string key)
    {
        var match = Regex.Match(text, $@"""{Regex.Escape(key)}""\s+""([^""]+)""", RegexOptions.IgnoreCase);
        return match.Success ? match.Groups[1].Value.Trim() : string.Empty;
    }

    private static bool IsIgnoredGame(string name)
    {
        return IgnoredNamePatterns.Any(pattern => pattern.IsMatch(name));
    }

    [GeneratedRegex(@"""path""\s+""([^""]+)""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VdfPathRegex();

    private sealed record CompiledGameMatcher(string Name, IReadOnlyList<Regex> Patterns);
}
