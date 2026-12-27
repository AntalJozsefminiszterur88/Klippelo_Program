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
            var arguments = BuildArguments(request, probe.AudioTrackCount, tempPath, Environment.ProcessorCount);
            await MediaProcessRunner.RunAsync("ffmpeg", arguments, cancellationToken);

            var output = new FileInfo(tempPath);
            if (!output.Exists || output.Length == 0)
            {
                throw new InvalidOperationException("Az FFmpeg nem készített érvényes kimeneti videót.");
            }

            // Ugyanabban a könyvtárban készült, ezért a sikeres átnevezés
            // atomi: hibás vagy félkész fájl sosem írja felül az eredetit.
            await ReplaceSourceAsync(tempPath, request.Clip.FullPath, request.KeepOriginalAtPath);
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

    private static async Task ReplaceSourceAsync(string tempPath, string sourcePath, string? keepOriginalAtPath)
    {
        if (string.IsNullOrWhiteSpace(keepOriginalAtPath))
        {
            await WhenFreeAsync(sourcePath, () => File.Move(tempPath, sourcePath, overwrite: true));
            return;
        }

        // Az eredeti nem vész el: átkerül a megadott helyre, és csak utána lép a
        // helyére a vágott változat. Meglévő mentést sosem írunk felül.
        Directory.CreateDirectory(Path.GetDirectoryName(keepOriginalAtPath)
            ?? throw new InvalidOperationException("Az eredeti fájl mentési helye érvénytelen."));
        await WhenFreeAsync(sourcePath, () => File.Move(sourcePath, keepOriginalAtPath));
        try
        {
            File.Move(tempPath, sourcePath);
        }
        catch
        {
            // A klip nem tűnhet el: ha a csere nem sikerül, az eredeti visszakerül.
            File.Move(keepOriginalAtPath, sourcePath);
            throw;
        }
    }

    // Windows alatt a lejátszó még egy pillanatig foghatja a forrásfájlt, miután a
    // böngésző elengedte: rövid ideig újrapróbáljuk, mielőtt hibát jeleznénk.
    private static async Task WhenFreeAsync(string sourcePath, Action move)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                move();
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10 || !File.Exists(sourcePath))
                {
                    throw new InvalidOperationException(
                        $"A klip fájlja éppen használatban van, ezért nem cserélhető le. Állítsd meg a videót, és próbáld újra. ({error.Message})",
                        error);
                }

                await Task.Delay(200);
            }
        }
    }

    public static IReadOnlyList<string> BuildArguments(
        ClipTrimRequest request,
        int audioTrackCount,
        string tempPath,
        int processorCount)
    {
        var arguments = new List<string> { "-hide_banner", "-y" };
        var hasMiddleCut = request.RemoveMiddleStartSeconds.HasValue;
        var encoderThreads = MediaThreading.EncoderThreads(processorCount).ToString(CultureInfo.InvariantCulture);

        if (!hasMiddleCut)
        {
            var decoderThreads = MediaThreading.DecoderThreads(processorCount, inputCount: 1).ToString(CultureInfo.InvariantCulture);
            arguments.AddRange([
                "-threads", decoderThreads,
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
            var firstDuration = middleStart - request.KeepStartSeconds;
            var secondDuration = request.KeepEndSeconds - middleEnd;
            var decoderThreads = MediaThreading.DecoderThreads(processorCount, inputCount: 2).ToString(CultureInfo.InvariantCulture);
            var filterThreads = MediaThreading.FilterThreads(processorCount).ToString(CultureInfo.InvariantCulture);

            arguments.AddRange([
                "-filter_complex_threads", filterThreads,
                "-threads", decoderThreads, "-ss", Format(request.KeepStartSeconds), "-t", Format(firstDuration), "-i", request.Clip.FullPath,
                "-threads", decoderThreads, "-ss", Format(middleEnd), "-t", Format(secondDuration), "-i", request.Clip.FullPath
            ]);

            var filters = new List<string>
            {
                "[0:v:0]setpts=PTS-STARTPTS[v0]",
                "[1:v:0]setpts=PTS-STARTPTS[v1]"
            };
            for (var a = 0; a < audioTrackCount; a++)
            {
                filters.Add($"[0:a:{a}]asetpts=PTS-STARTPTS[a0_{a}]");
                filters.Add($"[1:a:{a}]asetpts=PTS-STARTPTS[a1_{a}]");
            }

            var part0Labels = "[v0]" + string.Concat(Enumerable.Range(0, audioTrackCount).Select(a => $"[a0_{a}]"));
            var part1Labels = "[v1]" + string.Concat(Enumerable.Range(0, audioTrackCount).Select(a => $"[a1_{a}]"));
            var audioOutLabels = string.Concat(Enumerable.Range(0, audioTrackCount).Select(a => $"[a{a}]"));
            filters.Add($"{part0Labels}{part1Labels}concat=n=2:v=1:a={audioTrackCount}[v]{audioOutLabels}");

            arguments.AddRange(["-filter_complex", string.Join(';', filters), "-map", "[v]"]);
            for (var a = 0; a < audioTrackCount; a++)
            {
                arguments.AddRange(["-map", $"[a{a}]"]);
            }
        }

        arguments.AddRange([
            "-map_metadata", "0",
            "-c:v", "libx264",
            "-threads", encoderThreads,
            "-preset", "veryfast",
            "-crf", "18",
            "-pix_fmt", "yuv420p"
        ]);

        if (audioTrackCount > 0)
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
        var output = await MediaProcessRunner.RunAsync(
            "ffprobe",
            ["-v", "error", "-show_entries", "format=duration", "-show_entries", "stream=codec_type", "-of", "json", path],
            cancellationToken);
        using var document = JsonDocument.Parse(output);
        var durationText = document.RootElement.GetProperty("format").GetProperty("duration").GetString();
        if (!double.TryParse(durationText, NumberStyles.Float, CultureInfo.InvariantCulture, out var duration) || duration <= 0)
        {
            throw new InvalidOperationException("A videó hossza nem olvasható ki.");
        }

        var audioTrackCount = document.RootElement.GetProperty("streams")
            .EnumerateArray()
            .Count(stream => string.Equals(
                stream.GetProperty("codec_type").GetString(), "audio", StringComparison.OrdinalIgnoreCase));
        return new ProbeInfo(duration, audioTrackCount);
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static void DeleteIfExists(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch { }
    }

    private sealed record ProbeInfo(double DurationSeconds, int AudioTrackCount);
}
