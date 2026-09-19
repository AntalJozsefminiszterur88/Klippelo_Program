using Klipper.Core.Models;

namespace Klipper.Core.Abstractions;

public interface IClipUploadService
{
    // The server publishes all files in one transaction, after private staging.
    Task UploadAsync(string serverUrl, IReadOnlyList<ClipUploadFile> files,
        CancellationToken cancellationToken = default,
        IProgress<ClipUploadProgress>? progress = null);
}
