namespace Klipper.Core.Abstractions;

public sealed record RemoteTag(int Id, string Name);
public sealed record RemoteVideoMetadata(string Name, IReadOnlyList<RemoteTag> Tags);

public interface IServerHashService
{
    Task<IReadOnlySet<string>> GetUploadedHashesAsync(
        string serverUrl,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, RemoteVideoMetadata>> GetUploadedMetadataAsync(
        string serverUrl,
        CancellationToken cancellationToken = default);
}
