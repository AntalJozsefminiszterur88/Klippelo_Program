namespace Klipper.Core.Models;

/// <summary>
/// A beépített rögzítő (klipper-capture) beállításai. A "builtin" klipforrás módban
/// a program maga veszi fel a képernyőt és a hangot, OBS nélkül.
/// </summary>
public sealed record BuiltInCaptureSettings
{
    /// <summary>
    /// Ide ír a rögzítő; innen szortírozza a kész klipeket a játékmappákba a
    /// meglévő szortírozó. A klipgyökéren belül van, hogy az áthelyezés azonos
    /// köteten, azonnal történjen.
    /// </summary>
    public const string IncomingFolderName = ".klipper-incoming";

    public static readonly IReadOnlyList<string> SupportedCodecs = ["h264", "hevc", "av1"];
    public static readonly IReadOnlyList<string> SupportedVideoBackends = ["auto", "kms", "x11"];

    /// <summary>Induljon-e magától a rögzítés, amikor a program fut.</summary>
    public bool AutoStart { get; init; } = true;

    /// <summary>Monitor azonosító; üres = elsődleges monitor.</summary>
    public string Monitor { get; init; } = string.Empty;

    public int Fps { get; init; } = 60;

    public string Codec { get; init; } = "h264";

    public int BitrateKbps { get; init; } = 12000;

    /// <summary>0 = natív felbontás; különben legfeljebb ekkora magasságra kicsinyít.</summary>
    public int MaxHeight { get; init; }

    public bool DrawCursor { get; init; } = true;

    /// <summary>Csak Linuxon számít: auto | kms | x11.</summary>
    public string VideoBackend { get; init; } = "auto";

    public int ShortClipSeconds { get; init; } = 15;

    public int LongClipSeconds { get; init; } = 30;

    /// <summary>Gyorsbillentyű a böngésző KeyboardEvent.code nevével, pl. "PageDown" vagy "Ctrl+Shift+F9".</summary>
    public string ShortClipHotkey { get; init; } = "PageDown";

    public string LongClipHotkey { get; init; } = "PageUp";

    public bool CaptureSystemAudio { get; init; } = true;

    public string SystemAudioDevice { get; init; } = string.Empty;

    public int SystemVolumePercent { get; init; } = 100;

    public bool CaptureMicrophone { get; init; } = true;

    public string MicrophoneDevice { get; init; } = string.Empty;

    public int MicrophoneVolumePercent { get; init; } = 100;

    /// <summary>A hang eltolása a képhez képest; pozitív = később szól.</summary>
    public int AudioOffsetMs { get; init; }

    public bool SaveSound { get; init; } = true;

    /// <summary>Linuxon a mentési hang kimenete (hogy ne kerüljön bele a következő klipbe).</summary>
    public string SaveSoundDevice { get; init; } = string.Empty;

    public int SaveSoundVolumePercent { get; init; } = 50;

    [System.Text.Json.Serialization.JsonIgnore]
    public int LongestClipSeconds => Math.Max(ShortClipSeconds, LongClipSeconds);

    public BuiltInCaptureSettings Normalized()
    {
        var codec = (Codec ?? string.Empty).Trim().ToLowerInvariant();
        var backend = (VideoBackend ?? string.Empty).Trim().ToLowerInvariant();

        return this with
        {
            Monitor = (Monitor ?? string.Empty).Trim(),
            Fps = Math.Clamp(Fps <= 0 ? 60 : Fps, 15, 240),
            Codec = SupportedCodecs.Contains(codec) ? codec : "h264",
            BitrateKbps = Math.Clamp(BitrateKbps <= 0 ? 12000 : BitrateKbps, 1000, 150000),
            MaxHeight = MaxHeight <= 0 ? 0 : Math.Clamp(MaxHeight, 360, 4320),
            VideoBackend = SupportedVideoBackends.Contains(backend) ? backend : "auto",
            ShortClipSeconds = Math.Clamp(ShortClipSeconds <= 0 ? 15 : ShortClipSeconds, 5, 300),
            LongClipSeconds = Math.Clamp(LongClipSeconds <= 0 ? 30 : LongClipSeconds, 5, 300),
            ShortClipHotkey = (ShortClipHotkey ?? string.Empty).Trim(),
            LongClipHotkey = (LongClipHotkey ?? string.Empty).Trim(),
            SystemAudioDevice = (SystemAudioDevice ?? string.Empty).Trim(),
            SystemVolumePercent = Math.Clamp(SystemVolumePercent, 0, 200),
            MicrophoneDevice = (MicrophoneDevice ?? string.Empty).Trim(),
            MicrophoneVolumePercent = Math.Clamp(MicrophoneVolumePercent, 0, 200),
            AudioOffsetMs = Math.Clamp(AudioOffsetMs, -500, 500),
            SaveSoundDevice = (SaveSoundDevice ?? string.Empty).Trim(),
            SaveSoundVolumePercent = Math.Clamp(SaveSoundVolumePercent, 0, 100),
        };
    }
}
