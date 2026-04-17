using System.Collections.ObjectModel;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;

namespace Klipper.App.ViewModels;

public sealed partial class MainWindowViewModel : ViewModelBase
{
    private readonly IAppSettingsStore settingsStore;
    private readonly IClipBrowserService clipBrowserService;
    private readonly IClipAnnotationStore annotationStore;
    private readonly IClipExportService clipExportService;
    private readonly IClipThumbnailService clipThumbnailService;

    private IReadOnlyDictionary<string, ClipAnnotation> annotations =
        new Dictionary<string, ClipAnnotation>(StringComparer.OrdinalIgnoreCase);

    private CancellationTokenSource? thumbnailLoadCts;
    private CancellationTokenSource? watcherRefreshCts;
    private FileSystemWatcher? sourceWatcher;
    private bool initialized;

    public event EventHandler<ClipExportResult>? ExportCompleted;

    public MainWindowViewModel(
        IAppSettingsStore settingsStore,
        IClipBrowserService clipBrowserService,
        IClipAnnotationStore annotationStore,
        IClipExportService clipExportService,
        IClipThumbnailService clipThumbnailService)
    {
        this.settingsStore = settingsStore;
        this.clipBrowserService = clipBrowserService;
        this.annotationStore = annotationStore;
        this.clipExportService = clipExportService;
        this.clipThumbnailService = clipThumbnailService;
    }

    public ObservableCollection<FolderEntryViewModel> Folders { get; } = [];

    public ObservableCollection<ClipItemViewModel> Clips { get; } = [];

    public string CurrentFolderLabel => BuildCurrentFolderLabel();

    public int ReadyClipCount => annotations.Values.Count(annotation => !string.IsNullOrWhiteSpace(annotation.CustomName));

    public string ReadyClipLabel => $"{ReadyClipCount} klip készen áll renderelésre";

    public bool HasSourceRoot => !string.IsNullOrWhiteSpace(SourceRootPath) && Directory.Exists(SourceRootPath);

    public bool HasClips => Clips.Count > 0;

    public bool HasFolders => Folders.Count > 0;

    public AppSettings CurrentSettings => new(SourceRootPath, ExportRootPath, ServerUrl);

    [ObservableProperty]
    private string sourceRootPath = string.Empty;

    [ObservableProperty]
    private string exportRootPath = string.Empty;

    [ObservableProperty]
    private string serverUrl = AppSettings.Empty.ServerUrl;

    [ObservableProperty]
    private string currentFolderPath = string.Empty;

    [ObservableProperty]
    private string statusMessage = "A fogaskerékkel állítsd be az OBS mappákat, és indulhat a klipnézés.";

    [ObservableProperty]
    private bool isBusy;

    public async Task InitializeAsync()
    {
        if (initialized)
        {
            return;
        }

        initialized = true;

        var settings = await settingsStore.LoadAsync();
        SourceRootPath = settings.SourceRootPath;
        ExportRootPath = settings.ExportRootPath;
        ServerUrl = string.IsNullOrWhiteSpace(settings.ServerUrl)
            ? AppSettings.Empty.ServerUrl
            : settings.ServerUrl;

        if (Directory.Exists(SourceRootPath))
        {
            ConfigureSourceWatcher();
            CurrentFolderPath = SourceRootPath;
            await LoadCurrentDirectoryAsync(SourceRootPath);
        }
        else
        {
            DisposeSourceWatcher();
            ClearDirectoryState();
            NotifyUiStateChanged();
        }
    }

    public async Task ApplySettingsAsync(AppSettings settings)
    {
        SourceRootPath = settings.SourceRootPath.Trim();
        ExportRootPath = settings.ExportRootPath.Trim();
        ServerUrl = settings.ServerUrl.Trim();

        await settingsStore.SaveAsync(new AppSettings(SourceRootPath, ExportRootPath, ServerUrl));

        if (Directory.Exists(SourceRootPath))
        {
            ConfigureSourceWatcher();
            CurrentFolderPath = SourceRootPath;
            await LoadCurrentDirectoryAsync(SourceRootPath);
        }
        else
        {
            DisposeSourceWatcher();
            ClearDirectoryState();
            StatusMessage = "Az új OBS forrásmappa még nem érhető el.";
            NotifyUiStateChanged();
        }
    }

    public async Task SaveAssignedNameAsync(ClipItemViewModel clip, string customName)
    {
        var trimmedName = customName.Trim();
        var annotation = new ClipAnnotation(
            ClipRelativePath: clip.RelativePath,
            CustomName: trimmedName,
            UpdatedAtUtc: DateTimeOffset.UtcNow);

        await annotationStore.SaveAsync(SourceRootPath, annotation);
        annotations = await annotationStore.LoadAsync(SourceRootPath);

        clip.AssignedName = trimmedName;
        StatusMessage = $"Név elmentve: {clip.DisplayName}";
        NotifyUiStateChanged();
    }

    public async Task ClearAssignedNameAsync(ClipItemViewModel clip)
    {
        await annotationStore.DeleteAsync(SourceRootPath, clip.RelativePath);
        annotations = await annotationStore.LoadAsync(SourceRootPath);

        clip.AssignedName = null;
        StatusMessage = $"Név törölve: {clip.FileName}";
        NotifyUiStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanRefresh))]
    private async Task RefreshAsync()
    {
        await LoadCurrentDirectoryAsync(string.IsNullOrWhiteSpace(CurrentFolderPath) ? SourceRootPath : CurrentFolderPath);
    }

    [RelayCommand(CanExecute = nameof(CanNavigateUp))]
    private async Task NavigateUpAsync()
    {
        var parent = Directory.GetParent(CurrentFolderPath);
        var nextPath = parent is null || IsSamePath(parent.FullName, SourceRootPath)
            ? SourceRootPath
            : parent.FullName;

        await LoadCurrentDirectoryAsync(nextPath);
    }

    [RelayCommand(CanExecute = nameof(CanOpenFolder))]
    private async Task OpenFolderAsync(FolderEntryViewModel? folder)
    {
        if (folder is null)
        {
            return;
        }

        await LoadCurrentDirectoryAsync(folder.FullPath);
    }

    [RelayCommand(CanExecute = nameof(CanExportNamedClips))]
    private async Task ExportNamedClipsAsync()
    {
        try
        {
            IsBusy = true;
            NotifyUiStateChanged();

            var allClips = await clipBrowserService.GetAllClipsAsync(SourceRootPath);
            annotations = await LoadAndPruneAnnotationsAsync(allClips);

            var namedClips = allClips
                .Where(clip => annotations.TryGetValue(clip.RelativePath, out var annotation)
                    && !string.IsNullOrWhiteSpace(annotation.CustomName))
                .Select(clip => new NamedClip(clip, annotations[clip.RelativePath].CustomName))
                .ToList();

            if (namedClips.Count == 0)
            {
                StatusMessage = "Nincs renderelhető, elnevezett klip.";
                return;
            }

            var request = new ClipExportRequest(
                SourceRootPath: SourceRootPath,
                ExportRootPath: ExportRootPath,
                ServerUrl: ServerUrl,
                Clips: namedClips);

            var result = await clipExportService.ExportAsync(request);
            StatusMessage = $"{result.ExportedCount} exportálva, {result.AlreadyUploadedCount} hash egyezés miatt kihagyva.";
            await LoadCurrentDirectoryAsync(string.IsNullOrWhiteSpace(CurrentFolderPath) ? SourceRootPath : CurrentFolderPath);
            ExportCompleted?.Invoke(this, result);
        }
        catch (Exception exception)
        {
            StatusMessage = $"Renderelési hiba: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
            NotifyUiStateChanged();
        }
    }

    private bool CanRefresh()
    {
        return !IsBusy && Directory.Exists(SourceRootPath);
    }

    private bool CanNavigateUp()
    {
        return !IsBusy
            && Directory.Exists(SourceRootPath)
            && !string.IsNullOrWhiteSpace(CurrentFolderPath)
            && !IsSamePath(CurrentFolderPath, SourceRootPath);
    }

    private bool CanOpenFolder(FolderEntryViewModel? folder)
    {
        return !IsBusy && folder is not null;
    }

    private bool CanExportNamedClips()
    {
        return !IsBusy
            && Directory.Exists(SourceRootPath)
            && !string.IsNullOrWhiteSpace(ExportRootPath)
            && !string.IsNullOrWhiteSpace(ServerUrl)
            && ReadyClipCount > 0;
    }

    private async Task LoadCurrentDirectoryAsync(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            ClearDirectoryState();
            NotifyUiStateChanged();
            return;
        }

        try
        {
            IsBusy = true;
            NotifyUiStateChanged();

            var allClips = await clipBrowserService.GetAllClipsAsync(SourceRootPath);
            annotations = await LoadAndPruneAnnotationsAsync(allClips);
            var snapshot = await clipBrowserService.GetDirectorySnapshotAsync(SourceRootPath, path);

            thumbnailLoadCts?.Cancel();
            thumbnailLoadCts?.Dispose();
            thumbnailLoadCts = new CancellationTokenSource();

            Folders.Clear();
            foreach (var folder in snapshot.Folders)
            {
                Folders.Add(new FolderEntryViewModel(folder));
            }

            Clips.Clear();
            var orderedClips = snapshot.Clips
                .OrderByDescending(clip => clip.ModifiedAtUtc)
                .ThenByDescending(clip => clip.FileName, StringComparer.OrdinalIgnoreCase)
                .ToList();

            foreach (var clip in orderedClips)
            {
                annotations.TryGetValue(clip.RelativePath, out var annotation);
                Clips.Add(new ClipItemViewModel(clip, annotation?.CustomName));
            }

            CurrentFolderPath = snapshot.CurrentPath;
            StatusMessage = orderedClips.Count == 0
                ? "Ebben a mappában nincs megjeleníthető klip."
                : $"{orderedClips.Count} klip betöltve időrendi nézetben.";

            _ = LoadThumbnailsAsync(Clips.ToList(), thumbnailLoadCts.Token);
        }
        catch (Exception exception)
        {
            ClearDirectoryState();
            StatusMessage = exception.Message;
        }
        finally
        {
            IsBusy = false;
            NotifyUiStateChanged();
        }
    }

    private async Task LoadThumbnailsAsync(
        IReadOnlyList<ClipItemViewModel> clips,
        CancellationToken cancellationToken)
    {
        foreach (var clip in clips)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            try
            {
                var thumbnailPath = await clipThumbnailService.GetThumbnailPathAsync(clip.Clip, cancellationToken);
                if (string.IsNullOrWhiteSpace(thumbnailPath) || !File.Exists(thumbnailPath))
                {
                    continue;
                }

                await using var stream = File.OpenRead(thumbnailPath);
                var bitmap = new Bitmap(stream);

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    clip.Thumbnail = bitmap;
                });
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch
            {
            }
        }
    }

    private void ClearDirectoryState()
    {
        thumbnailLoadCts?.Cancel();
        thumbnailLoadCts?.Dispose();
        thumbnailLoadCts = null;

        watcherRefreshCts?.Cancel();
        watcherRefreshCts?.Dispose();
        watcherRefreshCts = null;

        CurrentFolderPath = string.Empty;
        Folders.Clear();
        Clips.Clear();
        annotations = new Dictionary<string, ClipAnnotation>(StringComparer.OrdinalIgnoreCase);
    }

    private string BuildCurrentFolderLabel()
    {
        if (string.IsNullOrWhiteSpace(SourceRootPath) || string.IsNullOrWhiteSpace(CurrentFolderPath))
        {
            return "OBS root";
        }

        var relativePath = Path.GetRelativePath(SourceRootPath, CurrentFolderPath).Replace('\\', '/');
        return relativePath is "."
            ? "OBS root"
            : relativePath;
    }

    private void NotifyUiStateChanged()
    {
        OnPropertyChanged(nameof(CurrentFolderLabel));
        OnPropertyChanged(nameof(ReadyClipCount));
        OnPropertyChanged(nameof(ReadyClipLabel));
        OnPropertyChanged(nameof(HasSourceRoot));
        OnPropertyChanged(nameof(HasClips));
        OnPropertyChanged(nameof(HasFolders));
        OnPropertyChanged(nameof(CurrentSettings));

        RefreshCommand.NotifyCanExecuteChanged();
        NavigateUpCommand.NotifyCanExecuteChanged();
        OpenFolderCommand.NotifyCanExecuteChanged();
        ExportNamedClipsCommand.NotifyCanExecuteChanged();
    }

    private static bool IsSamePath(string left, string right)
    {
        return string.Equals(
            Path.GetFullPath(left).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(right).TrimEnd(Path.DirectorySeparatorChar),
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal);
    }

    private async Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadAndPruneAnnotationsAsync(
        IReadOnlyList<ClipFile> allClips)
    {
        var loadedAnnotations = await annotationStore.LoadAsync(SourceRootPath);
        var existingPaths = allClips
            .Select(clip => clip.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var staleKeys = loadedAnnotations.Keys
            .Where(relativePath => !existingPaths.Contains(relativePath))
            .ToList();

        foreach (var staleKey in staleKeys)
        {
            await annotationStore.DeleteAsync(SourceRootPath, staleKey);
        }

        if (staleKeys.Count == 0)
        {
            return loadedAnnotations;
        }

        return await annotationStore.LoadAsync(SourceRootPath);
    }

    private void ConfigureSourceWatcher()
    {
        DisposeSourceWatcher();

        if (!Directory.Exists(SourceRootPath))
        {
            return;
        }

        sourceWatcher = new FileSystemWatcher(SourceRootPath)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
        };

        sourceWatcher.Created += HandleSourceWatcherChanged;
        sourceWatcher.Deleted += HandleSourceWatcherChanged;
        sourceWatcher.Renamed += HandleSourceWatcherChanged;
        sourceWatcher.EnableRaisingEvents = true;
    }

    private void DisposeSourceWatcher()
    {
        if (sourceWatcher is null)
        {
            return;
        }

        sourceWatcher.Created -= HandleSourceWatcherChanged;
        sourceWatcher.Deleted -= HandleSourceWatcherChanged;
        sourceWatcher.Renamed -= HandleSourceWatcherChanged;
        sourceWatcher.Dispose();
        sourceWatcher = null;
    }

    private void HandleSourceWatcherChanged(object sender, FileSystemEventArgs e)
    {
        if (!HasSourceRoot)
        {
            return;
        }

        watcherRefreshCts?.Cancel();
        watcherRefreshCts?.Dispose();
        watcherRefreshCts = new CancellationTokenSource();
        var cancellationToken = watcherRefreshCts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(500, cancellationToken);
                if (cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                await Dispatcher.UIThread.InvokeAsync(async () =>
                {
                    if (!IsBusy && HasSourceRoot)
                    {
                        await LoadCurrentDirectoryAsync(string.IsNullOrWhiteSpace(CurrentFolderPath) ? SourceRootPath : CurrentFolderPath);
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        }, cancellationToken);
    }
}
