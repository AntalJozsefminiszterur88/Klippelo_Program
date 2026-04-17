using Klipper.Core.Models;

namespace Klipper.Core.Abstractions;

public interface IClipThumbnailService
{
    Task<string?> GetThumbnailPathAsync(ClipFile clip, CancellationToken cancellationToken = default);
}
