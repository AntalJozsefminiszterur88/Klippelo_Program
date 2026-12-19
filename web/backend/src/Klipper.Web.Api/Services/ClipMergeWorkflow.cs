using System.Security.Cryptography;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Media;
using Klipper.Web.Api.Contracts;

namespace Klipper.Web.Api.Services;

public sealed record MergeSourceBackup(ClipFile Clip, string BackupPath, string Hash, ClipAnnotation? Annotation);
public sealed record MergeUndoEntry(string Id, string Root, string OutputPath, string RelativePath, string Name,
    IReadOnlyList<MergeSourceBackup> Sources);

// Only the running backend owns this history. Backups make undo independent of
// trash cleanup, and originals remain in the system trash after a successful merge.
public sealed class MergeUndoHistory : IDisposable
{
    private readonly object gate = new();
    private readonly List<MergeUndoEntry> entries = [];
    public string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "klipper-merge-undo", Guid.NewGuid().ToString("N"));

    public void Add(MergeUndoEntry entry) { lock (gate) entries.Add(entry); }
    public void RenameOutput(string oldPath, string newPath, string relativePath)
    {
        lock (gate)
        {
            for (var i = 0; i < entries.Count; i++)
                if (WorkspacePaths.IsSamePath(entries[i].OutputPath, oldPath))
                    entries[i] = entries[i] with { OutputPath = newPath, RelativePath = relativePath };
        }
    }
    public MergeUndoEntry? Latest { get { lock (gate) return entries.LastOrDefault(); } }
    public void Complete(string id)
    {
        lock (gate)
        {
            var entry = entries.Last();
            if (entry.Id != id) throw new InvalidOperationException("A legutóbbi összevonás vonható vissza először.");
            entries.RemoveAt(entries.Count - 1);
            try { Directory.Delete(Path.Combine(DirectoryPath, id), true); } catch (IOException) { }
        }
    }
    public void Dispose()
    {
        lock (gate)
        {
            entries.Clear();
            try { if (Directory.Exists(DirectoryPath)) Directory.Delete(DirectoryPath, true); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}

public sealed class ClipMergeWorkflow(
    ClipCatalog catalog,
    IAppSettingsStore settingsStore,
    IClipAnnotationStore annotations,
    IClipTrashService trash,
    ClipMergeMediaService media,
    MergeUndoHistory history,
    SourceRootChangeMonitor monitor)
{
    public MergeUndoDto? UndoStatus() => history.Latest is { } entry
        ? new(entry.Id, entry.Name, entry.Sources.Count) : null;

    private async Task<MergeMediaPlan> PlanAsync(MergeClipsRequest request, CancellationToken ct)
    {
        if (request.RelativePaths is null || request.RelativePaths.Count is < 2 or > 24 ||
            request.RelativePaths.Any(string.IsNullOrWhiteSpace))
            throw new InvalidOperationException("2–24 klipet válassz az összevonáshoz.");
        var clips = new List<ClipFile>();
        foreach (var path in request.RelativePaths) clips.Add(await catalog.ResolveClipAsync(path, ct));
        return await media.PlanAsync(clips, ct);
    }

    public async Task<MergePreviewDto> PreviewAsync(MergeClipsRequest request, CancellationToken ct)
    {
        var plan = await PlanAsync(request, ct);
        return new(plan.Parts.Select(p => new MergePreviewPartDto(p.Input.Clip.RelativePath,
                p.Input.Clip.FileName, p.Input.Duration, p.TimelineStart, p.SkipSeconds, p.KeepSeconds, p.GapBeforeSeconds)).ToArray(),
            plan.Duration, plan.RemovedOverlap, plan.RemovedGaps, plan.RecordedAtUtc);
    }

    public async Task<MergeResultDto> MergeAsync(MergeClipsRequest request, CancellationToken ct)
    {
        var plan = await PlanAsync(request, ct);
        var settings = await settingsStore.LoadAsync(ct);
        var root = plan.Parts[0].Input.Clip.RootPath;
        if (!WorkspacePaths.IsSamePath(root, settings.GetActiveSourceRootPath()))
            throw new InvalidOperationException("A forrásmappa időközben megváltozott.");
        var directory = Path.GetDirectoryName(plan.Parts[0].Input.Clip.FullPath)!;
        var id = Guid.NewGuid().ToString("N");
        var name = $"Replay {plan.RecordedAtUtc.ToLocalTime():yyyy-MM-dd_HH-mm-ss}_merged_{id[..6]}.mp4";
        var outputPath = Path.Combine(directory, name);
        var relativePath = Path.GetRelativePath(root, outputPath).Replace('\\', '/');
        var tempPath = Path.Combine(directory, $".klipper-merge-{id}.tmp");
        var backupDir = Path.Combine(history.DirectoryPath, id);
        var committed = false;
        try
        {
            await media.RenderAsync(plan, tempPath, ct);
            var allAnnotations = await annotations.LoadAsync(root, ct);
            var sources = new MergeSourceBackup[plan.Parts.Count];
            Directory.CreateDirectory(backupDir);
            using (var gate = new SemaphoreSlim(MediaThreading.ParallelTaskLimit(plan.Parts.Count)))
            {
                await Task.WhenAll(plan.Parts.Select(async (part, index) =>
                {
                    await gate.WaitAsync(ct);
                    try
                    {
                        var clip = part.Input.Clip;
                        var current = new FileInfo(clip.FullPath);
                        if (!current.Exists || current.Length != clip.SizeBytes || current.LastWriteTimeUtc != clip.ModifiedAtUtc.UtcDateTime)
                            throw new InvalidOperationException("Egy forrásklip megváltozott az összevonás közben. Próbáld újra.");
                        var backup = Path.Combine(backupDir, index + ".backup");
                        var hash = await CopyAndHashAsync(clip.FullPath, backup, ct);
                        current.Refresh();
                        if (!current.Exists || current.Length != clip.SizeBytes || current.LastWriteTimeUtc != clip.ModifiedAtUtc.UtcDateTime)
                            throw new InvalidOperationException("Egy forrásklip megváltozott a másolás közben. Próbáld újra.");
                        allAnnotations.TryGetValue(clip.RelativePath, out var annotation);
                        sources[index] = new(clip, backup, hash, annotation);
                    }
                    finally { gate.Release(); }
                }));
            }
            ct.ThrowIfCancellationRequested();
            // Publishing and moving sources must finish even if the browser disconnects.
            var first = sources[0].Annotation;
            var title = string.IsNullOrWhiteSpace(request.CustomName)
                ? (first?.CustomName ?? "Összevont klip") : request.CustomName.Trim();
            File.SetLastWriteTimeUtc(tempPath, plan.RecordedAtUtc.UtcDateTime);
            File.Move(tempPath, outputPath);
            try
            {
                await annotations.SaveAsync(root, new ClipAnnotation(relativePath, title, DateTimeOffset.UtcNow,
                    first?.UploaderTagId, first?.SubjectTagId), CancellationToken.None);
            }
            catch
            {
                File.Delete(outputPath);
                throw;
            }
            history.Add(new(id, root, outputPath, relativePath, title, sources));
            committed = true;
            var warnings = new List<string>();
            foreach (var source in sources)
            {
                try { await trash.MoveToTrashAsync(source.Clip.FullPath, CancellationToken.None); }
                catch (Exception e)
                {
                    warnings.Add($"Az új klip elkészült, de az eredeti a helyén maradt: {source.Clip.FileName}. {e.Message}");
                }
            }
            monitor.MarkChanged("clips-merged");
            return new(relativePath, plan.Duration, id, warnings);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
            if (!committed && Directory.Exists(backupDir)) Directory.Delete(backupDir, true);
        }
    }

    public async Task<MergeUndoResultDto> UndoAsync(string id, CancellationToken ct)
    {
        var entry = history.Latest;
        if (entry is null || entry.Id != id)
            throw new InvalidOperationException("Ez az összevonás már nem vonható vissza. A legutóbbi műveletet válaszd; újraindításkor az előzmény törlődik.");
        // Preflight every destination before changing anything. Never overwrite a new clip.
        foreach (var source in entry.Sources)
        {
            if (!File.Exists(source.BackupPath)) throw new InvalidOperationException("A visszaállításhoz szükséges másolat nem található.");
            if (File.Exists(source.Clip.FullPath) && await HashAsync(source.Clip.FullPath, ct) != source.Hash)
                throw new InvalidOperationException($"A régi helyen már másik fájl található: {source.Clip.FileName}. Előbb nevezd át.");
        }
        ct.ThrowIfCancellationRequested();
        var restored = new List<string>();
        try
        {
            foreach (var source in entry.Sources)
            {
                var clip = source.Clip;
                if (!File.Exists(clip.FullPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(clip.FullPath)!);
                    await CopyAsync(source.BackupPath, clip.FullPath, CancellationToken.None);
                    restored.Add(clip.FullPath);
                    if (clip.CreatedAtUtcTicks > 0)
                        File.SetCreationTimeUtc(clip.FullPath, new DateTime(clip.CreatedAtUtcTicks, DateTimeKind.Utc));
                    File.SetLastWriteTimeUtc(clip.FullPath, clip.ModifiedAtUtc.UtcDateTime);
                }
                if (source.Annotation is { } annotation)
                    await annotations.SaveAsync(entry.Root, annotation, CancellationToken.None);
                else
                    await annotations.DeleteAsync(entry.Root, clip.RelativePath, CancellationToken.None);
            }
            // The merged clip is itself recoverable from the system trash.
            if (File.Exists(entry.OutputPath)) await trash.MoveToTrashAsync(entry.OutputPath, CancellationToken.None);
        }
        catch
        {
            // Restore the pre-undo file layout if trashing the merged clip fails.
            foreach (var path in restored) if (File.Exists(path)) File.Delete(path);
            throw;
        }
        history.Complete(id);
        monitor.MarkChanged("clip-merge-undone");
        return new(entry.Sources.Select(s => s.Clip.RelativePath).ToArray());
    }

    private static async Task<string> CopyAndHashAsync(string from, string to, CancellationToken ct)
    {
        using var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[128 * 1024];
        await using var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, useAsync: true);
        await using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, buffer.Length, useAsync: true);
        int read;
        while ((read = await input.ReadAsync(buffer, ct)) > 0)
        {
            hasher.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        return Convert.ToHexString(hasher.GetHashAndReset());
    }

    private static async Task CopyAsync(string from, string to, CancellationToken ct)
    {
        await using var input = File.OpenRead(from);
        await using var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await input.CopyToAsync(output, ct);
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var file = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
    }
}
