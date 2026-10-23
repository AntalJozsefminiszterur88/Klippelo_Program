using Klipper.Core.Models;

namespace Klipper.Core.Abstractions;

public interface IClipThumbnailService
{
    Task InvalidateAsync(ClipFile clip, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<string?> GetThumbnailPathAsync(ClipFile clip, CancellationToken cancellationToken = default);
}
