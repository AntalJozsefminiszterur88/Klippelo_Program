using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Klipper.Infrastructure.ObsSorter;

public sealed partial record WindowContext(string ProcessName, string WindowClass, string WindowTitle)
{
    public static WindowContext Empty { get; } = new(string.Empty, string.Empty, string.Empty);

    private static readonly HashSet<string> DesktopProcessNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "caja", "dolphin", "nautilus", "nemo", "nemo-desktop",
        "pcmanfm", "pcmanfm-qt", "thunar", "xfdesktop", "plasmashell",
        "explorer", "explorer.exe", "searchhost", "shellexperiencehost"
    };

    private static readonly HashSet<string> GenericClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "game", "java", "javaw.exe", "sdl app", "unitywndclass",
        "unrealwindow", "wine", "wine desktop", "wine x11 driver"
    };

    private static readonly HashSet<string> GenericProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "electron", "gamethread", "java", "javaw", "mainthread", "wine", "wine64", "wineserver"
    };

    public bool IsDesktop
    {
        get
        {
            var normalized = NormalizeText(ProcessName).Replace(" ", string.Empty, StringComparison.Ordinal);
            return DesktopProcessNames.Contains(normalized);
        }
    }

    public string MatchHaystack()
    {
        var parts = new List<string>(3);
        if (!string.IsNullOrWhiteSpace(ProcessName)) parts.Add(ProcessName);
        if (!string.IsNullOrWhiteSpace(WindowClass)) parts.Add(WindowClass);
        if (!IsDesktop && !string.IsNullOrWhiteSpace(WindowTitle)) parts.Add(WindowTitle);
        return string.Join(" | ", parts);
    }

    public string? ComputeWindowKey()
    {
        if (IsDesktop)
        {
            return null;
        }

        var process = (ProcessName ?? string.Empty).Trim().ToLowerInvariant();
        var classes = ExtractClassTokens(WindowClass);

        foreach (var name in classes)
        {
            if (SteamAppRegex().IsMatch(name))
            {
                return Sha256Hex(name);
            }
        }

        if ((!string.IsNullOrEmpty(process) && NonGameApplicationRegex().IsMatch(process))
            || classes.Any(name => NonGameApplicationRegex().IsMatch(name)))
        {
            return null;
        }

        var identity = classes.LastOrDefault(name => !string.IsNullOrEmpty(name) && !GenericClasses.Contains(name))
            ?? string.Empty;

        if (string.IsNullOrEmpty(identity) && classes.Count > 0 && !GenericProcesses.Contains(process))
        {
            identity = process;
        }

        if (string.IsNullOrEmpty(identity) && classes.Count == 0 && !string.IsNullOrEmpty(process) && !GenericProcesses.Contains(process))
        {
            identity = process;
        }

        return string.IsNullOrEmpty(identity) ? null : Sha256Hex(identity);
    }

    internal static string NormalizeText(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        return NonAlnumRegex().Replace(value.ToLowerInvariant(), " ").Trim();
    }

    private static List<string> ExtractClassTokens(string? windowClass)
    {
        if (string.IsNullOrWhiteSpace(windowClass))
        {
            return [];
        }

        var quoted = QuotedStringRegex().Matches(windowClass)
            .Select(match => match.Groups[1].Value.Trim().ToLowerInvariant())
            .Where(item => item.Length > 0)
            .ToList();

        if (quoted.Count > 0)
        {
            return quoted;
        }

        return [windowClass.Trim().ToLowerInvariant()];
    }

    private static string Sha256Hex(string text)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    [GeneratedRegex(@"[^a-z0-9]+", RegexOptions.CultureInvariant)]
    private static partial Regex NonAlnumRegex();

    [GeneratedRegex("\"([^\"]+)\"", RegexOptions.CultureInvariant)]
    private static partial Regex QuotedStringRegex();

    [GeneratedRegex(@"^steam_app_[0-9]+$", RegexOptions.CultureInvariant)]
    private static partial Regex SteamAppRegex();

    [GeneratedRegex(@"(?:^|[. ])(?:chrome|chromium|firefox|opera|vivaldi|edge|brave|discord(?:canary|ptb)?|steam|steamwebhelper|vlc|mpv|obs)(?:$|[. -])", RegexOptions.CultureInvariant)]
    private static partial Regex NonGameApplicationRegex();
}
