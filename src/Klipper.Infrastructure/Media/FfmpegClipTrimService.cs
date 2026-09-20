using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Media;

public sealed class FfmpegClipTrimService : IClipTrimService
{
    private static readonly HashSet<string> SupportedExtensions =
        new(StringComparer.OrdinalIgnoreCase) { ".mp4", ".m4v", ".mov", ".mkv" };

    private readonly SemaphoreSlim trimLock = new(1, 1);

    public async Task<ClipTrimResult> TrimAsync(
        ClipTrimRequest request,
        CancellationToken cancellationToken = default)
    {
        await trimLock.WaitAsync(cancellationToken);
        try
        {
            return await TrimCoreAsync(request, cancellationToken);
        }
        finally
        {
            trimLock.Release();
        }
    }

    private static async Task<ClipTrimResult> TrimCoreAsync(
        ClipTrimRequest request,
        CancellationToken cancellationToken)
    {
        if (!File.Exists(request.Clip.FullPath))
        {
            throw new FileNotFoundException("A vágandó klip nem található.", request.Clip.FullPath);
        }

        if (!SupportedExtensions.Contains(request.Clip.Extension))
        {
            throw new InvalidOperationException(
                $"Ez a formátum jelenleg nem vágható: {request.Clip.Extension}. Támogatott: MP4, M4V, MOV és MKV.");
        }

        var probe = await ProbeAsync(request.Clip.FullPath, cancellationToken);
        var duration = probe.DurationSeconds;
        Validate(request, duration);
        var originalLastWriteTimeUtc = File.GetLastWriteTimeUtc(request.Clip.FullPath);

        var removedMiddleDuration = request.RemoveMiddleStartSeconds.HasValue
            ? request.RemoveMiddleEndSeconds!.Value - request.RemoveMiddleStartSeconds.Value
            : 0;
        var outputDuration = request.KeepEndSeconds - request.KeepStartSeconds - removedMiddleDuration;
        var directory = Path.GetDirectoryName(request.Clip.FullPath)
            ?? throw new InvalidOperationException("A klip könyvtára nem határozható meg.");
        var tempPath = Path.Combine(
            directory,
            $".{Path.GetFileNameWithoutExtension(request.Clip.FileName)}.klipper-trim-{Guid.NewGuid():N}.tmp");

        try
        {
            var arguments = BuildArguments(request, probe.HasAudio, tempPath);
            await RunProcessAsync("ffmpeg", arguments, cancellationToken);

            var output = new FileInfo(tempPath);
            if (!output.Exists || output.Length == 0)
            {
                throw new InvalidOperationException("Az FFmpeg nem készített érvényes kimeneti videót.");
            }

            // Ugyanabban a könyvtárban készült, ezért a sikeres átnevezés
            // atomi: hibás vagy félkész fájl sosem írja felül az eredetit.
            File.Move(tempPath, request.Clip.FullPath, overwrite: true);
            // A klip készítési idejét az exportáló a fájl módosítási
            // idejéből égeti a videó metaadatába. A vágás technikai
            // fájlcseréje ezért nem írhatja át ezt az időpontot.
            File.SetLastWriteTimeUtc(request.Clip.FullPath, originalLastWriteTimeUtc);
            var finalFile = new FileInfo(request.Clip.FullPath);
            return new ClipTrimResult(duration, outputDuration, finalFile.Length);
        }
        finally
        {
            DeleteIfExists(tempPath);
        }
    }

    private static IReadOnlyList<string> BuildArguments(
        ClipTrimRequest request,
        bool hasAudio,
        string tempPath)
    {
        var arguments = new List<string> { "-hide_banner", "-y" };
        var hasMiddleCut = request.RemoveMiddleStartSeconds.HasValue;

        if (!hasMiddleCut)
        {
            arguments.AddRange([
                "-ss", Format(request.KeepStartSeconds),
                "-i", request.Clip.FullPath,
                "-t", Format(request.KeepEndSeconds - request.KeepStartSeconds),
                "-map", "0:v:0",
                "-map", "0:a?"
            ]);
        }
        else
        {
            var middleStart = request.RemoveMiddleStartSeconds!.Value;
            var middleEnd = request.RemoveMiddleEndSeconds!.Value;
            arguments.AddRange(["-i", request.Clip.FullPath]);

            var filter = hasAudio
                ? $"[0:v]trim=start={Format(request.KeepStartSeconds)}:end={Format(middleStart)},setpts=PTS-STARTPTS[v0];" +
                  $"[0:a]atrim=start={Format(request.KeepStartSeconds)}:end={Format(middleStart)},asetpts=PTS-STARTPTS[a0];" +
                  $"[0:v]trim=start={Format(middleEnd)}:end={Format(request.KeepEndSeconds)},setpts=PTS-STARTPTS[v1];" +
                  $"[0:a]atrim=start={Format(middleEnd)}:end={Format(request.KeepEndSeconds)},asetpts=PTS-STARTPTS[a1];" +
                  "[v0][a0][v1][a1]concat=n=2:v=1:a=1[v][a]"
                : $"[0:v]trim=start={Format(request.KeepStartSeconds)}:end={Format(middleStart)},setpts=PTS-STARTPTS[v0];" +
                  $"[0:v]trim=start={Format(middleEnd)}:end={Format(request.KeepEndSeconds)},setpts=PTS-STARTPTS[v1];" +
                  "[v0][v1]concat=n=2:v=1:a=0[v]";

            arguments.AddRange(["-filter_complex", filter, "-map", "[v]"]);
            if (hasAudio)
            {
                arguments.AddRange(["-map", "[a]"]);
            }
        }

        arguments.AddRange([
            "-map_metadata", "0",
            "-c:v", "libx264",
            "-preset", "veryfast",
            "-crf", "18",
            "-pix_fmt", "yuv420p"
        ]);

        if (hasAudio)
        {
            arguments.AddRange(["-c:a", "aac", "-b:a", "192k"]);
        }

        var extension = request.Clip.Extension.ToLowerInvariant();
        if (extension is ".mp4" or ".m4v" or ".mov")
        {
            arguments.AddRange(["-movflags", "+faststart"]);
        }

        arguments.AddRange(["-f", extension switch
        {
            ".mkv" => "matroska",
            ".mov" => "mov",
            _ => "mp4"
        }]);
        arguments.Add(tempPath);
        return arguments;
    }

    private static void Validate(ClipTrimRequest request, double duration)
    {
        if (!double.IsFinite(request.KeepStartSeconds) ||
            !double.IsFinite(request.KeepEndSeconds) ||
            request.KeepStartSeconds < 0 ||
            request.KeepEndSeconds > duration + 0.1 ||
            request.KeepEndSeconds - request.KeepStartSeconds < 0.2)
        {
            throw new InvalidOperationException("A megtartandó kezdő- és végpont érvénytelen.");
        }

        if (request.RemoveMiddleStartSeconds.HasValue != request.RemoveMiddleEndSeconds.HasValue)
        {
            throw new InvalidOperationException("A középső kivágás mindkét végpontja kötelező.");
        }

        if (!request.RemoveMiddleStartSeconds.HasValue)
        {
            return;
        }

        var start = request.RemoveMiddleStartSeconds.Value;
        var end = request.RemoveMiddleEndSeconds!.Value;
        if (!double.IsFinite(start) || !double.IsFinite(end) ||
            start <= request.KeepStartSeconds ||
            end >= request.KeepEndSeconds ||
            end - start < 0.1 ||
            start - request.KeepStartSeconds < 0.1 ||
            request.KeepEndSeconds - end < 0.1)
        {
            throw new InvalidOperationException("A középső kivágásnak a megtartott tartományon belül kell lennie.");
        }
    }

    private static async Task<ProbeInfo> ProbeAsync(string path, CancellationToken cancellationToken)
    {
        var output = await RunProcessAsync(
            "ffprobe",
            ["-v", "error", "-show_entries", "format=duration", "-show_entries", "stream=codec_type", "-of", "json", path],
            cancellationToken,
            returnStandardOutput: true);
        using var document = JsonDocument.Parse(output);
        var durationText = document.RootElement.GetProperty("format").GetProperty("duration").GetString();
        if (!double.TryParse(durationText, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || duration <= 0)
        {
            throw new InvalidOperationException("A videó hossza nem olvasható ki.");
        }

        var hasAudio = document.RootElement.GetProperty("streams")
            .EnumerateArray()
            .Any(stream => string.Equals(
                stream.GetProperty("codec_type").GetString(), "audio", StringComparison.OrdinalIgnoreCase));
        return new ProbeInfo(duration, hasAudio);
    }

    private static async Task<string> RunProcessAsync(
        string fileName,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken,
        bool returnStandardOutput = false)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException($"A(z) {fileName} folyamat nem indult el.");
            var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);
            var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
                throw;
            }

            var standardError = await standardErrorTask;
            var standardOutput = await standardOutputTask;
            if (process.ExitCode != 0)
            {
                if (standardError.Length > 2000) standardError = standardError[^2000..];
                throw new InvalidOperationException($"{fileName} hiba: {standardError.Trim()}");
            }

            return returnStandardOutput ? standardOutput : string.Empty;
        }
        catch (Win32Exception exception)
        {
            throw new InvalidOperationException($"A(z) {fileName} nem található.", exception);
        }
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static void DeleteIfExists(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }

    private sealed record ProbeInfo(double DurationSeconds, bool HasAudio);
}
