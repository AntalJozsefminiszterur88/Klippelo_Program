using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Klipper.Infrastructure.Network;

namespace Klipper.Web.Api.Services;

public sealed record RemoteTagDto(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("usage_count")] int UsageCount = 0,
    [property: JsonPropertyName("color")] string? Color = null,
    [property: JsonPropertyName("is_uploader")] bool IsUploader = false);

public sealed class ServerTagService(
    IHttpClientFactory httpClientFactory,
    KlipperApiAuth apiAuth,
    ILogger<ServerTagService> logger)
{
    public const string HttpClientName = "ServerTags";

    private static readonly string[] TagPalette =
    [
        "#1E81EB", "#0AA67A", "#E67E22", "#9B59B6",
        "#E74C3C", "#16A085", "#2980B9", "#D35400",
        "#27AE60", "#8E44AD", "#C0392B", "#2C3E50"
    ];

    public async Task<(IReadOnlyList<RemoteTagDto> Tags, bool Reachable)> GetTagsAsync(
        string? serverUrl,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(serverUrl))
        {
            return ([], false);
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            var endpoint = $"{serverUrl.Trim().TrimEnd('/')}/api/tags";
            using var response = await client.GetAsync(endpoint, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                return ([], false);
            }

            var tags = await response.Content.ReadFromJsonAsync<List<RemoteTagDto>>(cancellationToken: cancellationToken);
            return (tags ?? [], true);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogDebug(error, "Nem sikerült lekérdezni a szerver címkéit.");
            return ([], false);
        }
    }

    public Task<(RemoteTagDto? Tag, string? Warning)> EnsureTagAsync(
        string? serverUrl,
        string name,
        CancellationToken cancellationToken = default)
        => EnsureTagAsync(serverUrl, name, isUploader: false, cancellationToken);

    public async Task<(RemoteTagDto? Tag, string? Warning)> EnsureTagAsync(
        string? serverUrl,
        string name,
        bool isUploader,
        CancellationToken cancellationToken = default)
    {
        var trimmedName = (name ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmedName) || string.IsNullOrWhiteSpace(serverUrl))
        {
            return (null, null);
        }

        var (tags, reachable) = await GetTagsAsync(serverUrl, cancellationToken);
        if (!reachable)
        {
            return (null, "A profil helyben mentve lett, de a szerver jelenleg nem érhető el. Ha később elérhető lesz, automatikusan összekapcsolódik.");
        }

        var existing = tags.FirstOrDefault(tag =>
            string.Equals(tag.Name?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && (!isUploader || existing.IsUploader))
        {
            return (existing, null);
        }

        try
        {
            var client = httpClientFactory.CreateClient(HttpClientName);
            var endpoint = $"{serverUrl.Trim().TrimEnd('/')}/api/tags";
            using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
            {
                Content = JsonContent.Create(new
                {
                    name = trimmedName,
                    color = PickTagColor(trimmedName),
                    is_uploader = isUploader,
                }),
            };

            var secret = apiAuth.ResolveSecret();
            if (!string.IsNullOrWhiteSpace(secret))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret);
            }

            using var response = await client.SendAsync(request, cancellationToken);
            if (response.IsSuccessStatusCode)
            {
                try
                {
                    var created = await response.Content.ReadFromJsonAsync<RemoteTagDto>(cancellationToken: cancellationToken);
                    if (created is not null && created.Id > 0)
                    {
                        return (created, null);
                    }
                }
                catch (JsonException)
                {
                    // Fall back to re-fetching /api/tags.
                }

                var (refreshedTags, refreshedReachable) = await GetTagsAsync(serverUrl, cancellationToken);
                if (refreshedReachable)
                {
                    var matched = refreshedTags.FirstOrDefault(tag =>
                        string.Equals(tag.Name?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase));
                    if (matched is not null)
                    {
                        return (matched, null);
                    }
                }

                return (null, null);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception error)
        {
            logger.LogDebug(error, "Nem sikerült automatikusan létrehozni a címkét a szerveren: {Name}", trimmedName);
        }

        return (null,
            "A profil helyben mentve lett, de a szerveren a címke automatikus létrehozása nem sikerült (pl. admin jogosultság szükséges). Ha a weboldalon létrehozod ugyanezzel a névvel, automatikusan összekapcsolódik.");
    }

    private static string PickTagColor(string name)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(name.ToLowerInvariant()));
        return TagPalette[hash[0] % TagPalette.Length];
    }
}
