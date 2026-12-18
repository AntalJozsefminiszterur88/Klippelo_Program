namespace Klipper.App.Services;

public interface IVideoPreviewController : IDisposable
{
    event EventHandler? StateChanged;

    bool IsAvailable { get; }

    string StatusMessage { get; }

    void AttachToHost(IntPtr handle, string handleDescriptor);

    void DetachFromHost();

    void ReportHostError(string message);

    Task LoadPlaylistAsync(
        IReadOnlyList<string> filePaths,
        int startIndex,
        CancellationToken cancellationToken = default);

    Task<int?> GetPlaylistPositionAsync(CancellationToken cancellationToken = default);

    Task<PlaybackSnapshot?> GetPlaybackSnapshotAsync(CancellationToken cancellationToken = default);

    Task SelectPlaylistIndexAsync(int index, CancellationToken cancellationToken = default);

    Task OpenAsync(string filePath, CancellationToken cancellationToken = default);

    Task SeekToAsync(double positionSeconds, bool exact = true, bool dropIfBusy = false, CancellationToken cancellationToken = default);

    Task TogglePlayPauseAsync(CancellationToken cancellationToken = default);

    Task StopAsync(CancellationToken cancellationToken = default);
}
