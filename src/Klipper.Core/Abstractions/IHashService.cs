namespace Klipper.Core.Abstractions;

public interface IHashService
{
    Task<string?> ComputeHashAsync(string filePath, CancellationToken cancellationToken = default);
}
