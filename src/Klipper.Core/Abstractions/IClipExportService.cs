using Klipper.Core.Models;

namespace Klipper.Core.Abstractions;

public interface IClipExportService
{
    Task<ClipExportResult> ExportAsync(
        ClipExportRequest request,
        CancellationToken cancellationToken = default,
        IProgress<ClipExportProgress>? progress = null);
}
