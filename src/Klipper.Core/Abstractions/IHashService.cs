namespace Klipper.Core.Abstractions;

public interface IHashService
{
    Task InvalidateAsync(string filePath, CancellationToken cancellationToken = default) => Task.CompletedTask;

    Task<string?> ComputeHashAsync(string filePath, CancellationToken cancellationToken = default);
}
