using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;

namespace Klipper.Web.Api.Services;

public sealed record TrimUndoEntry(
    string RelativePath,
    string BackupFileName,
    double OriginalDurationSeconds,
    long OriginalSizeBytes,
    DateTimeOffset TrimmedAtUtc);

/// <summary>
/// A vágás előtti eredeti fájlok nyilvántartása. Az eredetik a forrásmappa rejtett
/// <c>.klipper-trim-undo</c> almappájában vannak (ugyanazon a meghajtón, így az áthelyezés
/// azonnali), mellettük egy index.json mondja meg, melyik klipé melyik. Egy kliphez
/// mindig a legelső, vágatlan felvétel marad meg: a visszavonás azt hozza vissza.
/// A mentések <see cref="Retention"/> után a kukába kerülnek, hogy ne teljen meg a lemez.
/// </summary>
public sealed class TrimUndoStore(
    IClipTrashService trash,
    ILogger<TrimUndoStore>? logger = null,
    TimeProvider? timeProvider = null)
{
    public const string FolderName = ".klipper-trim-undo";
    public static readonly TimeSpan Retention = TimeSpan.FromDays(14);

    private const string IndexFileName = "index.json";
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);
    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object gate = new();
    private readonly Dictionary<string, Dictionary<string, TrimUndoEntry>> roots = new(PathComparer);
    private readonly Dictionary<string, DateTimeOffset> lastPrune = new(PathComparer);
    private readonly TimeProvider clock = timeProvider ?? TimeProvider.System;

    public DateTimeOffset Now => clock.GetUtcNow();

    public static string GetFolderPath(string root) => Path.Combine(NormalizeRoot(root), FolderName);

    public string GetBackupPath(string root, TrimUndoEntry entry) =>
        Path.Combine(GetFolderPath(root), entry.BackupFileName);

    /// <summary>A klip visszaállítható eredetije, ha van, és a fájl tényleg megvan.</summary>
    public TrimUndoEntry? Find(string root, string relativePath)
    {
        lock (gate)
        {
            var entries = LoadLocked(root);
            var key = NormalizeKey(relativePath);
            if (!entries.TryGetValue(key, out var entry))
            {
                return null;
            }

            if (File.Exists(GetBackupPath(root, entry)))
            {
                return entry;
            }

            // A mentett fájlt kézzel törölték: a bejegyzés már nem ér semmit.
            entries.Remove(key);
            SaveLocked(root, entries);
            return null;
        }
    }

    /// <summary>Új, még nem létező hely az eredeti fájlnak. A mappát a vágás hozza létre.</summary>
    public static string ReserveBackupPath(ClipFile clip)
    {
        var baseName = Path.GetFileNameWithoutExtension(clip.FileName);
        if (baseName.Length > 160)
        {
            baseName = baseName[..160];
        }

        // Beszédes név, hogy a mappában (vagy a kukában) kézzel is felismerhető legyen.
        var fileName = $"{baseName} (eredeti {Guid.NewGuid().ToString("N")[..8]}){clip.Extension}";
        return Path.Combine(GetFolderPath(clip.RootPath), fileName);
    }

    public void Add(string root, TrimUndoEntry entry)
    {
        lock (gate)
        {
            var entries = LoadLocked(root);
            entries[NormalizeKey(entry.RelativePath)] = entry with { RelativePath = NormalizeKey(entry.RelativePath) };
            SaveLocked(root, entries);
        }
    }

    public bool Remove(string root, string relativePath)
    {
        lock (gate)
        {
            var entries = LoadLocked(root);
            if (!entries.Remove(NormalizeKey(relativePath)))
            {
                return false;
            }

            SaveLocked(root, entries);
            return true;
        }
    }

    /// <summary>Átnevezett klip: az eredetije az új néven is visszaállítható marad.</summary>
    public void Rename(string root, string oldRelativePath, string newRelativePath)
    {
        lock (gate)
        {
            var entries = LoadLocked(root);
            var oldKey = NormalizeKey(oldRelativePath);
            if (!entries.Remove(oldKey, out var entry))
            {
                return;
            }

            var newKey = NormalizeKey(newRelativePath);
            entries[newKey] = entry with { RelativePath = newKey };
            SaveLocked(root, entries);
        }
    }

    /// <summary>A klipet törölték: az eredetije is a kukába kerül, nem marad árván a lemezen.</summary>
    public async Task DiscardAsync(string root, string relativePath)
    {
        TrimUndoEntry? entry;
        lock (gate)
        {
            LoadLocked(root).TryGetValue(NormalizeKey(relativePath), out entry);
        }

        if (entry is not null && await TryTrashAsync(GetBackupPath(root, entry)))
        {
            Remove(root, entry.RelativePath);
        }
    }

    /// <summary>A lejárt mentések a kukába kerülnek. Óránként legfeljebb egyszer fut le.</summary>
    public async Task PruneAsync(string root, CancellationToken cancellationToken = default)
    {
        List<TrimUndoEntry> expired;
        lock (gate)
        {
            var key = NormalizeRoot(root);
            var now = Now;
            if (lastPrune.TryGetValue(key, out var last) && now - last < PruneInterval)
            {
                return;
            }

            lastPrune[key] = now;
            expired = LoadLocked(root).Values.Where(entry => now - entry.TrimmedAtUtc > Retention).ToList();
        }

        foreach (var entry in expired)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (await TryTrashAsync(GetBackupPath(root, entry)))
            {
                Remove(root, entry.RelativePath);
            }
        }
    }

    private async Task<bool> TryTrashAsync(string path)
    {
        if (!File.Exists(path))
        {
            return true;
        }

        try
        {
            await trash.MoveToTrashAsync(path, CancellationToken.None);
            return true;
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            // Marad a helyén, a következő alkalommal újra megpróbáljuk.
            logger?.LogWarning(error, "A vágás előtti mentést nem sikerült a kukába tenni: {Path}", path);
            return false;
        }
    }

    private Dictionary<string, TrimUndoEntry> LoadLocked(string root)
    {
        var key = NormalizeRoot(root);
        if (roots.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var entries = new Dictionary<string, TrimUndoEntry>(PathComparer);
        var indexPath = Path.Combine(GetFolderPath(root), IndexFileName);
        try
        {
            if (File.Exists(indexPath))
            {
                var stored = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(indexPath), JsonOptions);
                foreach (var entry in stored?.Entries ?? [])
                {
                    if (!string.IsNullOrWhiteSpace(entry.RelativePath) && !string.IsNullOrWhiteSpace(entry.BackupFileName)
                        // A fájlnév nem mutathat ki a mentések mappájából.
                        && entry.BackupFileName == Path.GetFileName(entry.BackupFileName))
                    {
                        entries[NormalizeKey(entry.RelativePath)] = entry;
                    }
                }
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(error, "A vágások visszavonási listája nem olvasható: {Path}", indexPath);
        }

        roots[key] = entries;
        return entries;
    }

    private void SaveLocked(string root, Dictionary<string, TrimUndoEntry> entries)
    {
        var folder = GetFolderPath(root);
        var indexPath = Path.Combine(folder, IndexFileName);
        try
        {
            if (entries.Count == 0)
            {
                // Üres lista: nem hagyunk magunk után fölösleges fájlt és mappát.
                if (File.Exists(indexPath))
                {
                    File.Delete(indexPath);
                }

                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                {
                    Directory.Delete(folder);
                }

                return;
            }

            var directory = Directory.CreateDirectory(folder);
            if (OperatingSystem.IsWindows() && !directory.Attributes.HasFlag(FileAttributes.Hidden))
            {
                directory.Attributes |= FileAttributes.Hidden;
            }

            var tempPath = indexPath + ".tmp";
            File.WriteAllText(tempPath, JsonSerializer.Serialize(new IndexFile(1, entries.Values.ToList()), JsonOptions));
            File.Move(tempPath, indexPath, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger?.LogWarning(error, "A vágások visszavonási listája nem menthető: {Path}", indexPath);
        }
    }

    private static string NormalizeRoot(string root) =>
        Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static string NormalizeKey(string relativePath) => relativePath.Trim().Replace('\\', '/');

    private sealed record IndexFile(int Version, List<TrimUndoEntry> Entries);
}
