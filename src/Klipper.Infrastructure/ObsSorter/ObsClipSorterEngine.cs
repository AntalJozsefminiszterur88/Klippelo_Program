using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace Klipper.Infrastructure.ObsSorter;

public sealed record ObsSorterStatusSnapshot(
    bool IsEnabled,
    bool IsRunning,
    string WatchingPath,
    string OutputRootPath,
    int LoadedGamesCount,
    string? LastSortedClip,
    string? LastSortedFolder,
    DateTimeOffset? LastSortedAtUtc,
    string? LastError,
    string? ActiveWindowSummary);

public sealed class ObsClipSorterEngine
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".mkv", ".mov", ".flv", ".ts", ".m4v", ".avi", ".webm"
    };

    private static readonly char[] InvalidFolderChars = Path.GetInvalidFileNameChars()
        .Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|'])
        .Distinct()
        .ToArray();

    private readonly IActiveWindowDetector windowDetector;
    private readonly GameMatcherIndex gameMatcher;
    private readonly ILogger logger;
    private readonly TimeSpan quietWindow;
    private readonly TimeSpan contextSampleInterval;
    private readonly TimeSpan recentGameWindow;
    private readonly object gate = new();

    private readonly Dictionary<string, PendingClip> pending = new(StringComparer.Ordinal);
    private string incomingDir = string.Empty;
    private string outputRoot = string.Empty;
    private bool isEnabled;
    private bool isRunning;
    private DateTimeOffset lastSampleUtc = DateTimeOffset.MinValue;
    private WindowContext currentContext = WindowContext.Empty;
    private WindowContext lastGameContext = WindowContext.Empty;
    private string? currentGameName;
    private string? lastGameName;
    private DateTimeOffset lastGameSeenUtc = DateTimeOffset.MinValue;

    private string? lastSortedClip;
    private string? lastSortedFolder;
    private DateTimeOffset? lastSortedAtUtc;
    private string? lastError;

    public event Action<string>? ClipSorted;

    public ObsClipSorterEngine(
        IActiveWindowDetector windowDetector,
        GameMatcherIndex gameMatcher,
        ILogger logger,
        TimeSpan? quietWindow = null,
        TimeSpan? contextSampleInterval = null,
        TimeSpan? recentGameWindow = null)
    {
        this.windowDetector = windowDetector;
        this.gameMatcher = gameMatcher;
        this.logger = logger;
        this.quietWindow = quietWindow ?? TimeSpan.FromSeconds(1.5);
        this.contextSampleInterval = contextSampleInterval ?? TimeSpan.FromSeconds(1.0);
        this.recentGameWindow = recentGameWindow ?? TimeSpan.FromSeconds(8.0);
    }

    public bool IsEnabled
    {
        get { lock (gate) return isEnabled; }
    }

    public ObsSorterStatusSnapshot GetStatus()
    {
        lock (gate)
        {
            var summary = string.IsNullOrWhiteSpace(currentContext.ProcessName)
                ? currentContext.WindowTitle
                : string.IsNullOrWhiteSpace(currentContext.WindowTitle)
                    ? currentContext.ProcessName
                    : $"{currentContext.ProcessName} — {currentContext.WindowTitle}";

            return new ObsSorterStatusSnapshot(
                IsEnabled: isEnabled,
                IsRunning: isRunning,
                WatchingPath: incomingDir,
                OutputRootPath: outputRoot,
                LoadedGamesCount: gameMatcher.Count,
                LastSortedClip: lastSortedClip,
                LastSortedFolder: lastSortedFolder,
                LastSortedAtUtc: lastSortedAtUtc,
                LastError: lastError,
                ActiveWindowSummary: string.IsNullOrWhiteSpace(summary) ? null : summary);
        }
    }

    public void Configure(
        bool enabled,
        string? watchIncomingDir,
        string? destinationOutputRoot,
        bool processExistingImmediately = true)
    {
        lock (gate)
        {
            pending.Clear();
            lastError = null;

            if (!enabled || string.IsNullOrWhiteSpace(watchIncomingDir) || string.IsNullOrWhiteSpace(destinationOutputRoot))
            {
                isEnabled = false;
                isRunning = false;
                incomingDir = (watchIncomingDir ?? string.Empty).Trim();
                outputRoot = (destinationOutputRoot ?? string.Empty).Trim();
                return;
            }

            incomingDir = Path.GetFullPath(watchIncomingDir.Trim());
            outputRoot = Path.GetFullPath(destinationOutputRoot.Trim());
            isEnabled = true;

            if (!Directory.Exists(incomingDir))
            {
                isRunning = false;
                lastError = $"Az OBS kimeneti mappa nem található: {incomingDir}";
                return;
            }

            isRunning = true;

            if (processExistingImmediately)
            {
                var nowUtc = DateTimeOffset.UtcNow;
                foreach (var (name, size) in ScanIncomingFiles(incomingDir))
                {
                    pending[name] = new PendingClip(
                        Size: size,
                        LastChangeUtc: nowUtc - quietWindow,
                        Context: WindowContext.Empty,
                        IsFilm: false,
                        IsStartupOrphan: true);
                }
            }
        }
    }

    public void SetRunningState(bool running)
    {
        lock (gate)
        {
            isRunning = isEnabled && running;
        }
    }

    public void Tick(DateTimeOffset nowUtc)
    {
        string currentIncoming;
        string currentOutput;

        lock (gate)
        {
            if (!isEnabled)
            {
                return;
            }

            currentIncoming = incomingDir;
            currentOutput = outputRoot;
        }

        if (!Directory.Exists(currentIncoming))
        {
            lock (gate)
            {
                isRunning = false;
                lastError = $"Az OBS kimeneti mappa nem érhető el: {currentIncoming}";
            }
            return;
        }

        lock (gate)
        {
            isRunning = true;
            if (lastError?.StartsWith("Az OBS kimeneti mappa", StringComparison.Ordinal) == true)
            {
                lastError = null;
            }
        }

        SampleWindowContext(nowUtc, force: false);

        var present = ScanIncomingFiles(currentIncoming);

        lock (gate)
        {
            foreach (var missing in pending.Keys.Where(name => !present.ContainsKey(name)).ToList())
            {
                pending.Remove(missing);
            }
        }

        foreach (var (name, size) in present)
        {
            PendingClip? existing;
            lock (gate)
            {
                pending.TryGetValue(name, out existing);
            }

            if (existing is null)
            {
                SampleWindowContext(nowUtc, force: true);
                var contextForClip = ResolveContextForNewClip(nowUtc);
                var isFilm = windowDetector.IsFilmPlayerActive(contextForClip);
                lock (gate)
                {
                    pending[name] = new PendingClip(
                        Size: size,
                        LastChangeUtc: nowUtc,
                        Context: contextForClip,
                        IsFilm: isFilm,
                        IsStartupOrphan: false);
                }
                continue;
            }

            if (size != existing.Size)
            {
                existing.Size = size;
                existing.LastChangeUtc = nowUtc;
                continue;
            }

            if (nowUtc - existing.LastChangeUtc < quietWindow)
            {
                continue;
            }

            DispatchClip(currentIncoming, currentOutput, name, existing, nowUtc);
        }
    }

    private void SampleWindowContext(DateTimeOffset nowUtc, bool force)
    {
        lock (gate)
        {
            if (!force && nowUtc - lastSampleUtc < contextSampleInterval)
            {
                return;
            }
            lastSampleUtc = nowUtc;
        }

        var context = windowDetector.GetActiveWindow();
        var game = gameMatcher.Match(context);

        lock (gate)
        {
            currentContext = context;
            currentGameName = game;
            if (!string.IsNullOrEmpty(game))
            {
                lastGameContext = context;
                lastGameName = game;
                lastGameSeenUtc = nowUtc;
            }
        }
    }

    private WindowContext ResolveContextForNewClip(DateTimeOffset nowUtc)
    {
        lock (gate)
        {
            if (!string.IsNullOrEmpty(currentGameName))
            {
                return currentContext;
            }

            if (!string.IsNullOrEmpty(lastGameName) && nowUtc - lastGameSeenUtc <= recentGameWindow)
            {
                return lastGameContext;
            }

            return currentContext;
        }
    }

    private void DispatchClip(
        string currentIncoming,
        string currentOutput,
        string name,
        PendingClip clip,
        DateTimeOffset nowUtc)
    {
        var sourcePath = Path.Combine(currentIncoming, name);
        if (!File.Exists(sourcePath))
        {
            lock (gate) pending.Remove(name);
            return;
        }

        if (!CanOpenExclusively(sourcePath))
        {
            clip.LastChangeUtc = nowUtc;
            return;
        }

        var folderName = PickFolderName(clip);
        var destinationDir = Path.Combine(currentOutput, folderName);

        try
        {
            Directory.CreateDirectory(destinationDir);
            var destinationPath = GetUniqueDestination(Path.Combine(destinationDir, name));
            File.Move(sourcePath, destinationPath);

            if (!clip.IsFilm && !clip.IsStartupOrphan)
            {
                var windowKey = clip.Context.ComputeWindowKey();
                if (!string.IsNullOrEmpty(windowKey))
                {
                    WriteOriginFile(destinationPath, windowKey);
                }
            }

            lock (gate)
            {
                pending.Remove(name);
                lastSortedClip = Path.GetFileName(destinationPath);
                lastSortedFolder = folderName;
                lastSortedAtUtc = nowUtc;
                lastError = null;
            }

            logger.LogInformation("OBS klip szortírozva: {Clip} -> {Folder}", name, folderName);

            try
            {
                ClipSorted?.Invoke(destinationPath);
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "A ClipSorted esemény feldolgozása sikertelen: {Clip}", destinationPath);
            }
        }
        catch (FileNotFoundException)
        {
            lock (gate) pending.Remove(name);
        }
        catch (IOException error)
        {
            clip.LastChangeUtc = nowUtc;
            lock (gate) lastError = $"Várakozás a fájlra ({name}): {error.Message}";
        }
        catch (Exception error)
        {
            clip.LastChangeUtc = nowUtc;
            lock (gate) lastError = error.Message;
            logger.LogWarning(error, "Nem sikerült a klip szortírozása: {Clip}", name);
        }
    }

    private string PickFolderName(PendingClip clip)
    {
        if (clip.IsFilm)
        {
            return "Film";
        }

        var matched = gameMatcher.Match(clip.Context);
        if (!string.IsNullOrWhiteSpace(matched))
        {
            return SanitizeFolderName(matched);
        }

        return "Discord";
    }

    private static Dictionary<string, long> ScanIncomingFiles(string directory)
    {
        var result = new Dictionary<string, long>(StringComparer.Ordinal);
        try
        {
            foreach (var info in new DirectoryInfo(directory).EnumerateFiles("*", SearchOption.TopDirectoryOnly))
            {
                if (info.Name.StartsWith('.'))
                {
                    continue;
                }

                if (!SupportedExtensions.Contains(info.Extension))
                {
                    continue;
                }

                result[info.Name] = info.Length;
            }
        }
        catch
        {
            // Directory temporarily unavailable.
        }

        return result;
    }

    private static bool CanOpenExclusively(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void WriteOriginFile(string clipPath, string windowKey)
    {
        var dir = Path.GetDirectoryName(clipPath)!;
        var fileName = Path.GetFileName(clipPath);
        var originPath = Path.Combine(dir, $".{fileName}.klipper-origin.json");
        if (File.Exists(originPath))
        {
            return;
        }

        var payload = JsonSerializer.Serialize(new { windowKey, clipId = Guid.NewGuid() });
        File.WriteAllText(originPath, payload);
    }

    private static string GetUniqueDestination(string targetPath)
    {
        var dir = Path.GetDirectoryName(targetPath)!;
        var stem = Path.GetFileNameWithoutExtension(targetPath);
        var ext = Path.GetExtension(targetPath);

        var candidate = targetPath;
        var index = 1;
        while (File.Exists(candidate) || File.Exists(Path.Combine(dir, $".{Path.GetFileName(candidate)}.klipper-origin.json")))
        {
            candidate = Path.Combine(dir, $"{stem}_{index}{ext}");
            index++;
        }

        return candidate;
    }

    public static string SanitizeFolderName(string rawName)
    {
        var cleaned = new string(rawName
            .Select(ch => InvalidFolderChars.Contains(ch) ? '_' : ch)
            .ToArray())
            .Trim()
            .Trim('.');

        return string.IsNullOrWhiteSpace(cleaned) ? "Discord" : cleaned;
    }

    private sealed class PendingClip(
        long Size,
        DateTimeOffset LastChangeUtc,
        WindowContext Context,
        bool IsFilm,
        bool IsStartupOrphan)
    {
        public long Size { get; set; } = Size;
        public DateTimeOffset LastChangeUtc { get; set; } = LastChangeUtc;
        public WindowContext Context { get; } = Context;
        public bool IsFilm { get; } = IsFilm;
        public bool IsStartupOrphan { get; } = IsStartupOrphan;
    }
}
