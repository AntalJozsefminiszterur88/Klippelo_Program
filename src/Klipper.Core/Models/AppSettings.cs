using System.Text.Json.Serialization;

namespace Klipper.Core.Models;

public static class ClipSourceModes
{
    public const string Obs = "obs";
    public const string Medal = "medal";
    public const string BuiltIn = "builtin";

    public static string Normalize(string? value)
    {
        var trimmed = value?.Trim();
        if (string.Equals(trimmed, Medal, StringComparison.OrdinalIgnoreCase))
        {
            return Medal;
        }

        return string.Equals(trimmed, BuiltIn, StringComparison.OrdinalIgnoreCase)
            ? BuiltIn
            : Obs;
    }

    public static bool Is(string? value, string mode) =>
        string.Equals(Normalize(value), mode, StringComparison.Ordinal);

    /// <summary>
    /// Igaz azokra a módokra, ahol a program a háttérben is dolgozik
    /// (klipeket szortíroz, illetve beépített módban fel is vesz).
    /// </summary>
    public static bool HasBackgroundWork(string? value) => !Is(value, Medal);
}

public sealed record AppSettings
{
    public const string DefaultServerUrl = "https://umkgl.duckdns.org";

    public static AppSettings Empty { get; } = new();

    [JsonConstructor]
    public AppSettings()
    {
    }

    public AppSettings(
        string SourceRootPath,
        string ExportRootPath,
        string ServerUrl,
        string? ClipSourceMode = null,
        string? ObsOutputPath = null,
        bool? KeepRunningInBackgroundWhenObs = null,
        string? MedalClipsJsonPath = null,
        string? MedalSourceRootPath = null,
        string? ActiveUploaderProfile = null,
        IReadOnlyList<string>? UploaderProfiles = null,
        BuiltInCaptureSettings? BuiltInCapture = null)
    {
        this.BuiltInCapture = BuiltInCapture ?? new BuiltInCaptureSettings();
        this.SourceRootPath = SourceRootPath ?? string.Empty;
        this.ExportRootPath = ExportRootPath ?? string.Empty;
        this.ServerUrl = ServerUrl ?? string.Empty;
        this.ClipSourceMode = ClipSourceModes.Normalize(ClipSourceMode);
        this.ObsOutputPath = ObsOutputPath ?? string.Empty;
        this.KeepRunningInBackgroundWhenObs = KeepRunningInBackgroundWhenObs ?? true;
        this.MedalClipsJsonPath = MedalClipsJsonPath ?? string.Empty;
        this.MedalSourceRootPath = MedalSourceRootPath ?? string.Empty;
        this.ActiveUploaderProfile = ActiveUploaderProfile ?? string.Empty;
        this.UploaderProfiles = UploaderProfiles ?? [];
    }

    public string SourceRootPath { get; init; } = string.Empty;

    public string ExportRootPath { get; init; } = string.Empty;

    public string ServerUrl { get; init; } = DefaultServerUrl;

    public string ClipSourceMode { get; init; } = ClipSourceModes.Obs;

    public string ObsOutputPath { get; init; } = string.Empty;

    public bool KeepRunningInBackgroundWhenObs { get; init; } = true;

    public string MedalClipsJsonPath { get; init; } = string.Empty;

    public string MedalSourceRootPath { get; init; } = string.Empty;

    public string ActiveUploaderProfile { get; init; } = string.Empty;

    public IReadOnlyList<string> UploaderProfiles { get; init; } = [];

    public BuiltInCaptureSettings BuiltInCapture { get; init; } = new();

    public string GetActiveSourceRootPath()
    {
        var mode = ClipSourceModes.Normalize(ClipSourceMode);
        if (string.Equals(mode, ClipSourceModes.Medal, StringComparison.Ordinal))
        {
            return MedalSourceRootPath;
        }

        if (string.Equals(mode, ClipSourceModes.BuiltIn, StringComparison.Ordinal))
        {
            return SourceRootPath;
        }

        return string.IsNullOrWhiteSpace(SourceRootPath) ? ObsOutputPath : SourceRootPath;
    }

    /// <summary>
    /// Beépített módban a rögzítő ebbe a mappába ment; üres, ha nincs klipgyökér.
    /// </summary>
    public string GetBuiltInIncomingPath()
    {
        var root = (SourceRootPath ?? string.Empty).Trim();
        return string.IsNullOrWhiteSpace(root)
            ? string.Empty
            : Path.Combine(root, BuiltInCaptureSettings.IncomingFolderName);
    }

    public AppSettings Normalized()
    {
        var activeProfile = (ActiveUploaderProfile ?? string.Empty).Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var normalizedProfiles = new List<string>();

        if (UploaderProfiles is not null)
        {
            foreach (var profile in UploaderProfiles)
            {
                var trimmed = (profile ?? string.Empty).Trim();
                if (!string.IsNullOrWhiteSpace(trimmed) && seen.Add(trimmed))
                {
                    normalizedProfiles.Add(trimmed);
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(activeProfile) && seen.Add(activeProfile))
        {
            normalizedProfiles.Add(activeProfile);
        }

        return this with
        {
            SourceRootPath = (SourceRootPath ?? string.Empty).Trim(),
            ExportRootPath = (ExportRootPath ?? string.Empty).Trim(),
            ServerUrl = (ServerUrl ?? string.Empty).Trim(),
            ClipSourceMode = ClipSourceModes.Normalize(ClipSourceMode),
            ObsOutputPath = (ObsOutputPath ?? string.Empty).Trim(),
            MedalClipsJsonPath = (MedalClipsJsonPath ?? string.Empty).Trim(),
            MedalSourceRootPath = (MedalSourceRootPath ?? string.Empty).Trim(),
            ActiveUploaderProfile = activeProfile,
            UploaderProfiles = normalizedProfiles,
            BuiltInCapture = (BuiltInCapture ?? new BuiltInCaptureSettings()).Normalized(),
        };
    }
}
