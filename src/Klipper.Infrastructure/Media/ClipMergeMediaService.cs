using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Media;

public sealed record MergeMediaInput(ClipFile Clip, double Duration, int Width, int Height,
    int AudioTracks, IReadOnlyDictionary<string, double> Packets, DateTimeOffset EstimatedStart);
public sealed record MergeMediaPart(MergeMediaInput Input, double TimelineStart, double SkipSeconds,
    double KeepSeconds, double GapBeforeSeconds);
public sealed record MergeMediaPlan(IReadOnlyList<MergeMediaPart> Parts, double Duration,
    double RemovedOverlap, double RemovedGaps, DateTimeOffset RecordedAtUtc);

/// <summary>Aligns OBS replay packets before removing the repeated part of each clip.</summary>
public sealed class ClipMergeMediaService
{
    public async Task<MergeMediaPlan> PlanAsync(IReadOnlyList<ClipFile> clips, CancellationToken ct = default)
    {
        if (clips.Count is < 2 or > 24)
            throw new InvalidOperationException("2–24 klipet válassz az összevonáshoz.");
        if (clips.Select(c => c.FullPath).Distinct(OperatingSystem.IsWindows()
                ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal).Count() != clips.Count)
            throw new InvalidOperationException("Egy klip csak egyszer szerepelhet a kijelölésben.");

        var inputs = new MergeMediaInput[clips.Count];
        using (var gate = new SemaphoreSlim(MediaThreading.ParallelTaskLimit(clips.Count)))
        {
            await Task.WhenAll(clips.Select(async (clip, index) =>
            {
                await gate.WaitAsync(ct);
                try { inputs[index] = await ProbeAsync(clip, ct); }
                finally { gate.Release(); }
            }));
        }
        if (inputs.Any(i => i.Width != inputs[0].Width || i.Height != inputs[0].Height ||
                            i.AudioTracks != inputs[0].AudioTracks))
            throw new InvalidOperationException("Azonos képméretű és azonos számú hangsávot tartalmazó klipek vonhatók össze.");

        // Packet timestamps are relative to the visible beginning (OBS files may also
        // contain negative preroll packets). Shared payloads identify the exact offset,
        // including cases where a longer, later replay starts before an earlier replay.
        var positions = new double?[inputs.Length];
        var starts = new double[inputs.Length];
        var groups = new int[inputs.Length];
        var group = 0;
        for (var seed = 0; seed < inputs.Length; seed++)
        {
            if (positions[seed].HasValue) continue;
            positions[seed] = 0;
            var queue = new Queue<int>();
            var members = new List<int>();
            queue.Enqueue(seed);
            while (queue.TryDequeue(out var i))
            {
                members.Add(i);
                for (var j = 0; j < inputs.Length; j++)
                {
                    if (i == j) continue;
                    var offset = SharedOffset(inputs[i], inputs[j]);
                    if (!offset.HasValue) continue;
                    var candidate = positions[i]!.Value + offset.Value;
                    if (positions[j].HasValue)
                    {
                        if (Math.Abs(candidate - positions[j]!.Value) > 0.05)
                            throw new InvalidOperationException("A klipek idővonala nem illeszthető egyértelműen.");
                        continue;
                    }
                    positions[j] = candidate;
                    queue.Enqueue(j);
                }
            }
            var anchors = members.Select(i => inputs[i].EstimatedStart.ToUnixTimeMilliseconds() / 1000d - positions[i]!.Value)
                .Order().ToArray();
            var anchor = anchors[anchors.Length / 2];
            foreach (var i in members)
            {
                starts[i] = anchor + positions[i]!.Value;
                groups[i] = group;
            }
            group++;
        }

        var ordered = Enumerable.Range(0, inputs.Length).OrderBy(i => starts[i])
            .ThenByDescending(i => inputs[i].Duration).ToArray();
        var origin = starts[ordered[0]];
        var coveredUntil = origin;
        var previousGroup = groups[ordered[0]];
        var parts = new List<MergeMediaPart>();
        double duration = 0, overlap = 0, gaps = 0;
        foreach (var i in ordered)
        {
            var input = inputs[i];
            var skip = Math.Max(0, coveredUntil - starts[i]);
            if (skip > 0.1 && groups[i] != previousGroup)
                throw new InvalidOperationException("Az időbélyegek átfedést jeleznek, de a közös videórész nem igazolható. " +
                    "Válaszd az eredeti OBS-klipeket; az eltérően vágott vagy újrakódolt felvételek nem illeszthetők biztonságosan.");
            var gap = Math.Max(0, starts[i] - coveredUntil);
            skip = Math.Min(skip, input.Duration);
            var keep = input.Duration - skip;
            parts.Add(new(input, starts[i] - origin, skip, keep, gap));
            duration += keep;
            overlap += skip;
            gaps += gap;
            if (starts[i] + input.Duration > coveredUntil)
            {
                coveredUntil = starts[i] + input.Duration;
                previousGroup = groups[i];
            }
        }
        // Switch to the later recording at the BEGINNING of its overlap. The
        // tail of an OBS replay can have slightly less audio than video; using
        // its padded tail at a join would introduce a short silent interruption.
        var extending = parts.Select((part, index) => (part, index)).Where(p => p.part.KeepSeconds > 0.001).ToArray();
        for (var i = 0; i < extending.Length; i++)
        {
            var (part, index) = extending[i];
            var end = part.Input.Duration;
            if (i + 1 < extending.Length)
                end = Math.Min(end, extending[i + 1].part.TimelineStart - part.TimelineStart);
            parts[index] = part with { SkipSeconds = 0, KeepSeconds = end };
        }
        return new(parts, duration, overlap, gaps,
            inputs.Max(i => i.EstimatedStart.AddSeconds(i.Duration)).ToUniversalTime());
    }

    private static double? SharedOffset(MergeMediaInput a, MergeMediaInput b)
    {
        var differences = a.Packets.Where(p => b.Packets.ContainsKey(p.Key))
            .Select(p => (Offset: p.Value - b.Packets[p.Key], Time: p.Value)).ToArray();
        if (differences.Length < 6 || differences.Max(p => p.Time) - differences.Min(p => p.Time) < 0.1)
            return null;
        var offsets = differences.Select(p => p.Offset).Order().ToArray();
        var median = offsets[offsets.Length / 2];
        if (offsets.Count(value => Math.Abs(value - median) < 0.002) < offsets.Length * 0.98)
            return null;
        // Avoid connecting separate sessions that happen to contain repeated packets.
        var estimated = (b.EstimatedStart - a.EstimatedStart).TotalSeconds;
        return Math.Abs(median - estimated) <= 5 ? median : null;
    }

    public static IReadOnlyList<string> BuildRenderArguments(MergeMediaPlan plan, string outputPath, int processorCount)
    {
        var parts = plan.Parts.Where(p => p.KeepSeconds > 0.001).ToArray();
        var decoderThreads = MediaThreading.DecoderThreads(processorCount, parts.Length).ToString(CultureInfo.InvariantCulture);
        var filterThreads = MediaThreading.FilterThreads(processorCount).ToString(CultureInfo.InvariantCulture);
        var encoderThreads = MediaThreading.EncoderThreads(processorCount).ToString(CultureInfo.InvariantCulture);

        var args = new List<string> { "-hide_banner", "-loglevel", "error", "-n", "-filter_complex_threads", filterThreads };
        foreach (var part in parts) args.AddRange(["-threads", decoderThreads, "-i", part.Input.Clip.FullPath]);
        var filters = new List<string>();
        var labels = new List<string>();
        var tracks = parts[0].Input.AudioTracks;
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            var end = F(part.SkipSeconds + part.KeepSeconds);
            filters.Add($"[{i}:v:0]trim=start={F(part.SkipSeconds)}:end={end},setpts=PTS-STARTPTS,setsar=1,settb=AVTB[v{i}]");
            for (var a = 0; a < tracks; a++)
                filters.Add($"[{i}:a:{a}]atrim=start={F(part.SkipSeconds)}:end={end},asetpts=PTS-STARTPTS," +
                    $"aresample=48000:async=1:first_pts=0,aformat=channel_layouts=stereo,apad,atrim=duration={F(part.KeepSeconds)}[a{i}_{a}]");
            labels.Add($"[v{i}]" + string.Concat(Enumerable.Range(0, tracks).Select(a => $"[a{i}_{a}]")));
        }
        filters.Add(string.Concat(labels) + $"concat=n={parts.Length}:v=1:a={tracks}[v]" +
                    string.Concat(Enumerable.Range(0, tracks).Select(a => $"[a{a}]")));
        args.AddRange(["-filter_complex", string.Join(';', filters), "-map", "[v]"]);
        for (var a = 0; a < tracks; a++) args.AddRange(["-map", $"[a{a}]"]);
        args.AddRange(["-c:v", "libx264", "-threads", encoderThreads, "-preset", "veryfast", "-crf", "18", "-pix_fmt", "yuv420p",
            "-fps_mode", "vfr", "-c:a", "aac", "-b:a", "192k", "-metadata", $"creation_time={plan.RecordedAtUtc:O}",
            "-movflags", "+faststart", "-f", "mp4", outputPath]);
        return args;
    }

    public static IReadOnlyList<string> BuildVerifyArguments(string outputPath, int processorCount) =>
        [
            "-v", "error", "-xerror",
            "-threads", MediaThreading.DecoderThreads(processorCount, inputCount: 1).ToString(CultureInfo.InvariantCulture),
            "-i", outputPath, "-map", "0:v", "-map", "0:a?", "-f", "null", "-"
        ];

    public async Task RenderAsync(MergeMediaPlan plan, string outputPath, CancellationToken ct = default)
    {
        var args = BuildRenderArguments(plan, outputPath, Environment.ProcessorCount);
        var verifyArgs = BuildVerifyArguments(outputPath, Environment.ProcessorCount);
        try
        {
            await MediaProcessRunner.RunAsync("ffmpeg", args, ct);
            // A complete decode checks both the video and the audio before any source is trashed.
            await MediaProcessRunner.RunAsync("ffmpeg", verifyArgs, ct);
            var result = await ProbeDurationAsync(outputPath, ct);
            if (Math.Abs(result - plan.Duration) > 0.15 || new FileInfo(outputPath).Length == 0)
                throw new InvalidOperationException("Az összevont videó ellenőrzése sikertelen. Az eredeti klipek megmaradtak.");
        }
        catch
        {
            if (File.Exists(outputPath)) File.Delete(outputPath);
            throw;
        }
    }

    private static async Task<MergeMediaInput> ProbeAsync(ClipFile clip, CancellationToken ct)
    {
        var text = await MediaProcessRunner.RunAsync("ffprobe", ["-v", "error", "-show_streams", "-show_format", "-of", "json", clip.FullPath], ct);
        using var doc = JsonDocument.Parse(text);
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.FirstOrDefault(s => s.GetProperty("codec_type").GetString() == "video");
        if (video.ValueKind == JsonValueKind.Undefined)
            throw new InvalidOperationException($"Nincs videósáv: {clip.FileName}");
        var format = doc.RootElement.GetProperty("format");
        var duration = video.TryGetProperty("duration", out var d) ? Number(d) : Number(format.GetProperty("duration"));
        if (!double.IsFinite(duration) || duration <= 0 || duration > 600)
            throw new InvalidOperationException("Az összevonás legfeljebb 10 perces forrásklipeket támogat.");
        var end = clip.ModifiedAtUtc;
        // OBS replay names contain the save time, i.e. the END of the recording.
        var match = Regex.Match(clip.FileName, @"(?:Replay )?(\d{4}-\d{2}-\d{2}_\d{2}-\d{2}-\d{2})");
        if (match.Success && DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd_HH-mm-ss",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var saved))
            end = new DateTimeOffset(saved).ToUniversalTime();
        var videoStart = video.TryGetProperty("start_time", out var start) ? Number(start) : 0;
        var hashes = await MediaProcessRunner.RunAsync("ffprobe", ["-v", "error", "-select_streams", "v:0", "-show_packets",
            "-show_data_hash", "sha256", "-show_entries", "packet=pts_time,data_hash", "-of", "csv=p=0", clip.FullPath], ct, 16 * 1024 * 1024);
        var packets = new Dictionary<string, double>();
        var duplicates = new HashSet<string>();
        foreach (var line in hashes.Split('\n'))
        {
            var fields = line.Trim().Split(',');
            if (fields.Length != 2 || !double.TryParse(fields[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var pts)) continue;
            pts -= videoStart;
            if (pts < -0.001 || pts >= duration) continue;
            if (!packets.TryAdd(fields[1], pts)) duplicates.Add(fields[1]);
        }
        foreach (var hash in duplicates) packets.Remove(hash);
        return new(clip, duration, video.GetProperty("width").GetInt32(), video.GetProperty("height").GetInt32(),
            streams.Count(s => s.GetProperty("codec_type").GetString() == "audio"), packets, end.AddSeconds(-duration));
    }

    private static async Task<double> ProbeDurationAsync(string path, CancellationToken ct)
    {
        var text = await MediaProcessRunner.RunAsync("ffprobe", ["-v", "error", "-show_entries", "format=duration", "-of", "csv=p=0", path], ct);
        return double.Parse(text.Trim(), CultureInfo.InvariantCulture);
    }

    private static double Number(JsonElement value) => double.Parse(value.GetString()!, CultureInfo.InvariantCulture);
    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);
}
