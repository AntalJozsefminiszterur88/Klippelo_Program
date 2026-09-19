using Klipper.Core.Models;

namespace Klipper.Core.Abstractions;

public interface IClipTrimService
{
    Task<ClipTrimResult> TrimAsync(
        ClipTrimRequest request,
        CancellationToken cancellationToken = default);
}
