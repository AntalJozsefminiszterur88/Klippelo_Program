using System.Text.Json.Nodes;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Capture;

/// <summary>
/// Az alkalmazás beállításaiból előállítja a motor "start" parancsának config
/// objektumát (a mezőket a capture/README.md írja le).
/// </summary>
public static class CaptureConfigBuilder
{
    public const string FilePrefix = "Replay";

    /// <summary>
    /// A rövid klip a fájlnév végén kapja meg a hosszát ("_15s"), a hosszú az
    /// eredeti nevet viseli -- ugyanaz a szokás, mint az OBS-es Lua szkriptnél.
    /// </summary>
    public static string ShortClipSuffix(BuiltInCaptureSettings capture) => $"_{capture.ShortClipSeconds}s";

    public static JsonObject Build(AppSettings settings, string enginePath)
    {
        var capture = (settings.BuiltInCapture ?? new BuiltInCaptureSettings()).Normalized();

        var hotkeys = new JsonArray();
        if (!string.IsNullOrWhiteSpace(capture.ShortClipHotkey))
        {
            hotkeys.Add(new JsonObject
            {
                ["keys"] = capture.ShortClipHotkey,
                ["seconds"] = capture.ShortClipSeconds,
                ["suffix"] = ShortClipSuffix(capture),
            });
        }

        if (!string.IsNullOrWhiteSpace(capture.LongClipHotkey))
        {
            hotkeys.Add(new JsonObject
            {
                ["keys"] = capture.LongClipHotkey,
                ["seconds"] = capture.LongClipSeconds,
                ["suffix"] = string.Empty,
            });
        }

        var config = new JsonObject
        {
            ["outputDir"] = settings.GetBuiltInIncomingPath(),
            ["filePrefix"] = FilePrefix,
            ["replay"] = new JsonObject
            {
                // A leghosszabb klip + egy kulcskocka-köznyi és némi tartalék.
                ["bufferSeconds"] = capture.LongestClipSeconds + 5,
            },
            ["video"] = new JsonObject
            {
                ["monitor"] = capture.Monitor,
                ["fps"] = capture.Fps,
                ["codec"] = capture.Codec,
                ["bitrateKbps"] = capture.BitrateKbps,
                ["maxHeight"] = capture.MaxHeight,
                ["drawCursor"] = capture.DrawCursor,
                ["backend"] = capture.VideoBackend,
            },
            ["audio"] = new JsonObject
            {
                ["systemEnabled"] = capture.CaptureSystemAudio,
                ["systemDevice"] = capture.SystemAudioDevice,
                ["systemVolume"] = capture.SystemVolumePercent / 100.0,
                ["micEnabled"] = capture.CaptureMicrophone,
                ["micDevice"] = capture.MicrophoneDevice,
                ["micVolume"] = capture.MicrophoneVolumePercent / 100.0,
                ["bitrateKbps"] = 192,
                ["offsetMs"] = capture.AudioOffsetMs,
            },
            ["hotkeys"] = hotkeys,
            ["chime"] = new JsonObject
            {
                ["enabled"] = capture.SaveSound,
                ["device"] = capture.SaveSoundDevice,
                ["volume"] = capture.SaveSoundVolumePercent / 100.0,
            },
        };

        if (OperatingSystem.IsLinux())
        {
            config["linux"] = new JsonObject
            {
                ["kmsHelperPath"] = CaptureEngineLocator.GetKmsHelperPath(enginePath),
            };
        }

        return config;
    }
}
