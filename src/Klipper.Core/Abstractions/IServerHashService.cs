namespace Klipper.Core.Abstractions;

public interface IServerHashService
{
    Task<IReadOnlySet<string>> GetUploadedHashesAsync(
        string serverUrl,
        CancellationToken cancellationToken = default);
}
