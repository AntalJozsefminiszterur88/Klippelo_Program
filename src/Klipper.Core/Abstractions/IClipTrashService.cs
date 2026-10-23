namespace Klipper.Core.Abstractions;

public interface IClipTrashService
{
    Task MoveToTrashAsync(string fullPath, CancellationToken cancellationToken = default);
}
