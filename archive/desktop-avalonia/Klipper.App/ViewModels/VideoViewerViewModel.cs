using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Klipper.App.Services;

namespace Klipper.App.ViewModels;

public sealed partial class VideoViewerViewModel : ViewModelBase, IDisposable
{
    private static readonly TimeSpan LiveSeekDelay = TimeSpan.FromMilliseconds(70);
    private readonly Func<ClipItemViewModel, string, Task> saveAssignedNameAsync;
    private readonly Func<ClipItemViewModel, Task> clearAssignedNameAsync;
    private readonly IVideoPreviewController previewController;
    private readonly IReadOnlyList<ClipItemViewModel> clips;
    private CancellationTokenSource? playbackMonitorCts;
    private CancellationTokenSource? liveSeekCts;
    private int liveSeekVersion;
    private int currentIndex;
    private bool isSyncingPlaylistPosition;
    private bool isSeeking;
    private bool disposed;

    public VideoViewerViewModel(
        IReadOnlyList<ClipItemViewModel> clips,
        int initialIndex,
        IVideoPreviewController previewController,
        Func<ClipItemViewModel, string, Task> saveAssignedNameAsync,
        Func<ClipItemViewModel, Task> clearAssignedNameAsync)
    {
        if (clips.Count == 0)
        {
            throw new ArgumentException("Legalább egy klipnek elérhetőnek kell lennie a nézőben.", nameof(clips));
        }

        this.clips = clips;
        currentIndex = Math.Clamp(initialIndex, 0, clips.Count - 1);
        currentClip = clips[currentIndex];

        this.previewController = previewController;
        this.saveAssignedNameAsync = saveAssignedNameAsync;
        this.clearAssignedNameAsync = clearAssignedNameAsync;

        pendingName = CurrentClip.AssignedName ?? string.Empty;
        previewStatusMessage = previewController.StatusMessage;

        previewController.StateChanged += HandlePreviewStateChanged;
    }

    public IVideoPreviewController PreviewController => previewController;

    public string ViewerTitle => $"Klip néző · {CurrentClip.DisplayName}";

    public string ClipSummary => $"{CurrentClip.FileName} · {CurrentClip.SortLabel} · {CurrentClip.SizeLabel}";

    public string NavigationHint => "Bal / jobb nyíl: léptetés, kattintás a videóra: play / pause.";

    public string PlayPauseLabel => IsPaused ? "Play" : "Pause";

    public double SeekMaximum => Math.Max(DurationSeconds, 1);

    public string CurrentTimeLabel => FormatTime(isSeeking ? SeekValueSeconds : PositionSeconds);

    public string DurationLabel => FormatTime(DurationSeconds);

    [ObservableProperty]
    private ClipItemViewModel currentClip;

    [ObservableProperty]
    private string pendingName = string.Empty;

    [ObservableProperty]
    private string previewStatusMessage = "Preview inicializálása...";

    [ObservableProperty]
    private bool isBusy;

    [ObservableProperty]
    private double positionSeconds;

    [ObservableProperty]
    private double durationSeconds;

    [ObservableProperty]
    private double seekValueSeconds;

    [ObservableProperty]
    private bool isPaused;

    public async Task InitializeAsync()
    {
        await previewController.LoadPlaylistAsync(
            clips.Select(clip => clip.Clip.FullPath).ToArray(),
            currentIndex);
        PreviewStatusMessage = previewController.StatusMessage;
        StartPlaybackMonitor();
        NotifyUiStateChanged();
    }

    public async Task ShowPreviousFromUiAsync()
    {
        await NavigateToAsync(currentIndex - 1);
    }

    public async Task ShowNextFromUiAsync()
    {
        await NavigateToAsync(currentIndex + 1);
    }

    public async Task TogglePlaybackFromUiAsync()
    {
        await TogglePlaybackAsync();
    }

    public void BeginSeek()
    {
        isSeeking = true;
        NotifyUiStateChanged();
    }

    public void UpdateSeekPreview(double value)
    {
        if (!isSeeking)
        {
            return;
        }

        var clampedValue = Math.Clamp(value, 0, SeekMaximum);
        SeekValueSeconds = clampedValue;
        PositionSeconds = clampedValue;
        ScheduleLiveSeek(clampedValue);
    }

    public async Task CommitSeekAsync(double value)
    {
        CancelLiveSeek();

        isSeeking = false;
        var clampedValue = Math.Clamp(value, 0, SeekMaximum);
        SeekValueSeconds = clampedValue;
        PositionSeconds = clampedValue;
        await previewController.SeekToAsync(clampedValue);
        PreviewStatusMessage = previewController.StatusMessage;
        NotifyUiStateChanged();
    }

    [RelayCommand(CanExecute = nameof(CanShowPrevious))]
    private async Task ShowPreviousAsync()
    {
        await NavigateToAsync(currentIndex - 1);
    }

    [RelayCommand(CanExecute = nameof(CanShowNext))]
    private async Task ShowNextAsync()
    {
        await NavigateToAsync(currentIndex + 1);
    }

    [RelayCommand(CanExecute = nameof(CanSaveAssignedName))]
    private async Task SaveAssignedNameAsync()
    {
        try
        {
            IsBusy = true;
            NotifyUiStateChanged();
            await saveAssignedNameAsync(CurrentClip, PendingName);
            NotifyUiStateChanged();
        }
        finally
        {
            IsBusy = false;
            NotifyUiStateChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanClearAssignedName))]
    private async Task ClearAssignedNameAsync()
    {
        try
        {
            IsBusy = true;
            NotifyUiStateChanged();
            await clearAssignedNameAsync(CurrentClip);
            PendingName = string.Empty;
            NotifyUiStateChanged();
        }
        finally
        {
            IsBusy = false;
            NotifyUiStateChanged();
        }
    }

    [RelayCommand(CanExecute = nameof(CanControlPlayback))]
    private async Task TogglePlaybackAsync()
    {
        await previewController.TogglePlayPauseAsync();
        PreviewStatusMessage = previewController.StatusMessage;
    }

    [RelayCommand(CanExecute = nameof(CanControlPlayback))]
    private async Task StopPlaybackAsync()
    {
        await previewController.StopAsync();
        PreviewStatusMessage = previewController.StatusMessage;
    }

    partial void OnCurrentClipChanged(ClipItemViewModel value)
    {
        PendingName = value.AssignedName ?? string.Empty;
        NotifyUiStateChanged();
    }

    partial void OnPendingNameChanged(string value)
    {
        NotifyUiStateChanged();
    }

    partial void OnPositionSecondsChanged(double value)
    {
        if (!isSeeking)
        {
            SeekValueSeconds = value;
        }

        NotifyUiStateChanged();
    }

    partial void OnDurationSecondsChanged(double value)
    {
        NotifyUiStateChanged();
    }

    partial void OnSeekValueSecondsChanged(double value)
    {
        OnPropertyChanged(nameof(CurrentTimeLabel));
    }

    partial void OnIsPausedChanged(bool value)
    {
        NotifyUiStateChanged();
    }

    public void Dispose()
    {
        if (disposed)
        {
            return;
        }

        disposed = true;
        CancelLiveSeek();
        playbackMonitorCts?.Cancel();
        playbackMonitorCts?.Dispose();
        playbackMonitorCts = null;
        previewController.StateChanged -= HandlePreviewStateChanged;
        previewController.Dispose();
    }

    private bool CanShowPrevious()
    {
        return !IsBusy && currentIndex > 0;
    }

    private bool CanShowNext()
    {
        return !IsBusy && currentIndex < clips.Count - 1;
    }

    private bool CanSaveAssignedName()
    {
        return !IsBusy && !string.IsNullOrWhiteSpace(PendingName);
    }

    private bool CanClearAssignedName()
    {
        return !IsBusy && CurrentClip.HasAssignedName;
    }

    private bool CanControlPlayback()
    {
        return !IsBusy && previewController.IsAvailable;
    }

    private async Task NavigateToAsync(int nextIndex)
    {
        if (nextIndex < 0 || nextIndex >= clips.Count || nextIndex == currentIndex)
        {
            return;
        }

        currentIndex = nextIndex;
        CurrentClip = clips[currentIndex];
        await previewController.SelectPlaylistIndexAsync(currentIndex);
        PreviewStatusMessage = previewController.StatusMessage;
        NotifyUiStateChanged();
    }

    private void NotifyUiStateChanged()
    {
        OnPropertyChanged(nameof(ViewerTitle));
        OnPropertyChanged(nameof(ClipSummary));
        OnPropertyChanged(nameof(NavigationHint));
        OnPropertyChanged(nameof(CurrentClip));
        OnPropertyChanged(nameof(PlayPauseLabel));
        OnPropertyChanged(nameof(SeekMaximum));
        OnPropertyChanged(nameof(CurrentTimeLabel));
        OnPropertyChanged(nameof(DurationLabel));

        ShowPreviousCommand.NotifyCanExecuteChanged();
        ShowNextCommand.NotifyCanExecuteChanged();
        SaveAssignedNameCommand.NotifyCanExecuteChanged();
        ClearAssignedNameCommand.NotifyCanExecuteChanged();
        TogglePlaybackCommand.NotifyCanExecuteChanged();
        StopPlaybackCommand.NotifyCanExecuteChanged();
    }

    private void HandlePreviewStateChanged(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            PreviewStatusMessage = previewController.StatusMessage;
            NotifyUiStateChanged();
        });
    }

    private void StartPlaybackMonitor()
    {
        playbackMonitorCts?.Cancel();
        playbackMonitorCts?.Dispose();
        playbackMonitorCts = new CancellationTokenSource();
        _ = RunPlaybackMonitorAsync(playbackMonitorCts.Token);
    }

    private void ScheduleLiveSeek(double value)
    {
        CancelLiveSeek();

        liveSeekCts = new CancellationTokenSource();
        var cancellationToken = liveSeekCts.Token;
        var version = ++liveSeekVersion;
        _ = RunLiveSeekAsync(value, version, cancellationToken);
    }

    private async Task RunLiveSeekAsync(double value, int version, CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(LiveSeekDelay, cancellationToken);

            if (disposed || cancellationToken.IsCancellationRequested || version != liveSeekVersion)
            {
                return;
            }

            await previewController.SeekToAsync(value, exact: false, dropIfBusy: true, cancellationToken);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                PreviewStatusMessage = previewController.StatusMessage;
            });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private void CancelLiveSeek()
    {
        liveSeekCts?.Cancel();
        liveSeekCts?.Dispose();
        liveSeekCts = null;
    }

    private async Task RunPlaybackMonitorAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(200));

        while (!disposed && !cancellationToken.IsCancellationRequested)
        {
            try
            {
                await ApplyPlaybackSnapshotAsync(cancellationToken);
                await timer.WaitForNextTickAsync(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch
            {
                try
                {
                    await Task.Delay(300, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task ApplyPlaybackSnapshotAsync(CancellationToken cancellationToken)
    {
        if (disposed || isSyncingPlaylistPosition)
        {
            return;
        }

        isSyncingPlaylistPosition = true;

        try
        {
            var snapshot = await previewController.GetPlaybackSnapshotAsync(cancellationToken);

            await Dispatcher.UIThread.InvokeAsync(() =>
            {
                if (disposed)
                {
                    return;
                }

                if (snapshot is not null)
                {
                    var resolvedIndex = ResolveCurrentIndex(snapshot);
                    if (resolvedIndex is int position
                        && position >= 0
                        && position < clips.Count
                        && position != currentIndex)
                    {
                        currentIndex = position;
                        CurrentClip = clips[currentIndex];
                    }

                    DurationSeconds = snapshot.DurationSeconds ?? 0;
                    PositionSeconds = snapshot.PositionSeconds ?? 0;
                    IsPaused = snapshot.IsPaused ?? false;
                }

                PreviewStatusMessage = previewController.StatusMessage;
                NotifyUiStateChanged();
            });
        }
        finally
        {
            isSyncingPlaylistPosition = false;
        }
    }

    private int? ResolveCurrentIndex(PlaybackSnapshot snapshot)
    {
        if (snapshot.PlaylistPosition is int playlistPosition
            && playlistPosition >= 0
            && playlistPosition < clips.Count)
        {
            return playlistPosition;
        }

        if (string.IsNullOrWhiteSpace(snapshot.FilePath))
        {
            return null;
        }

        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        try
        {
            var normalizedSnapshotPath = Path.GetFullPath(snapshot.FilePath);

            for (var index = 0; index < clips.Count; index++)
            {
                if (string.Equals(
                    Path.GetFullPath(clips[index].Clip.FullPath),
                    normalizedSnapshotPath,
                    comparison))
                {
                    return index;
                }
            }
        }
        catch
        {
            for (var index = 0; index < clips.Count; index++)
            {
                if (string.Equals(clips[index].Clip.FullPath, snapshot.FilePath, comparison))
                {
                    return index;
                }
            }
        }

        return null;
    }

    private static string FormatTime(double totalSeconds)
    {
        if (double.IsNaN(totalSeconds) || double.IsInfinity(totalSeconds) || totalSeconds < 0)
        {
            totalSeconds = 0;
        }

        var time = TimeSpan.FromSeconds(totalSeconds);

        return time.TotalHours >= 1
            ? $"{(int)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}"
            : $"{time.Minutes:00}:{time.Seconds:00}";
    }
}
