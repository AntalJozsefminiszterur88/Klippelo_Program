using Klipper.Core.Models;

namespace Klipper.Core.Abstractions;

public interface IClipAnnotationStore
{
    Task<IReadOnlyDictionary<string, ClipAnnotation>> LoadAsync(
        string rootPath,
        CancellationToken cancellationToken = default);

    Task SaveAsync(
        string rootPath,
        ClipAnnotation annotation,
        CancellationToken cancellationToken = default);

    Task DeleteAsync(
        string rootPath,
        string clipRelativePath,
        CancellationToken cancellationToken = default);
}
