using System.Text.Json;
using Klipper.Core.Abstractions;

namespace Klipper.Infrastructure.Network;

public sealed class ServerHashService(HttpClient httpClient, KlipperApiAuth apiAuth) : IServerHashService
{
    public async Task<IReadOnlySet<string>> GetUploadedHashesAsync(
        string serverUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        var endpoint = $"{serverUrl.TrimEnd('/')}/api/videos/get-uploaded-hashes";
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = apiAuth.CreateBearerHeader();
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var hashes = await JsonSerializer.DeserializeAsync<List<string>>(stream, cancellationToken: cancellationToken)
            ?? [];

        return new HashSet<string>(hashes, StringComparer.OrdinalIgnoreCase);
    }

    public async Task<IReadOnlyDictionary<string, RemoteVideoMetadata>> GetUploadedMetadataAsync(
        string serverUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            return new Dictionary<string, RemoteVideoMetadata>();
        }

        var endpoint = $"{serverUrl.TrimEnd('/')}/api/videos/sync-metadata";
        using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
        request.Headers.Authorization = apiAuth.CreateBearerHeader();
        using var response = await httpClient.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var metadata = await JsonSerializer.DeserializeAsync<Dictionary<string, RemoteVideoMetadata>>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true }, cancellationToken: cancellationToken)
            ?? [];

        return metadata;
    }
}
