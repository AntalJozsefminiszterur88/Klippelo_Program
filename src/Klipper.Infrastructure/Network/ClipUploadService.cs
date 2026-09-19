using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Network;

public sealed class ClipUploadService(IHttpClientFactory clientFactory, IServerHashService serverHashes) : IClipUploadService
{
    public const string ClientName = "ClipUpload";
    public static readonly TimeSpan UploadTimeout = TimeSpan.FromMinutes(30);
    private sealed record BatchStatus(string[] ReceivedHashes, bool Committed);
    private sealed record BatchClip(string Hash, string Name, long Size, int[] Tags);
    private sealed record BatchManifest(BatchClip[] Clips);

    public async Task UploadAsync(string serverUrl, IReadOnlyList<ClipUploadFile> files,
        CancellationToken cancellationToken = default)
    {
        if (files.Count == 0) return;
        // Canonical ordering and a content-derived UUID let a completely restarted
        // client reopen the same server-side staging batch. The identifier changes
        // whenever any server-visible manifest field changes.
        var orderedFiles = files.OrderBy(file => file.Hash, StringComparer.OrdinalIgnoreCase).ToArray();
        var manifest = new BatchManifest(orderedFiles.Select(file => new BatchClip(
            file.Hash.ToLowerInvariant(),
            file.DisplayName,
            new FileInfo(file.FilePath).Length,
            new[] { file.UploaderTagId, file.SubjectTagId }
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .Order()
                .ToArray())).ToArray());
        var batchId = CreateStableBatchId(manifest);
        var endpoint = $"{serverUrl.TrimEnd('/')}/api/klipper/batches/{batchId}";
        using var client = clientFactory.CreateClient(ClientName);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "INTERNAL_BYPASS");

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var begin = await client.PostAsJsonAsync(endpoint, manifest, cancellationToken);
                await EnsureSuccessAsync(begin, cancellationToken);
                var status = await begin.Content.ReadFromJsonAsync<BatchStatus>(cancellationToken)
                    ?? throw new HttpRequestException("Üres csomagállapot érkezett a szervertől.");
                if (status.Committed) return;
                var received = new HashSet<string>(status.ReceivedHashes, StringComparer.OrdinalIgnoreCase);
                foreach (var file in orderedFiles)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (received.Contains(file.Hash)) continue;
                    using var content = new MultipartFormDataContent();
                    await using var stream = File.OpenRead(file.FilePath);
                    using var video = new StreamContent(stream);
                    video.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
                    content.Add(video, "video", Path.GetFileName(file.FilePath));
                    using var staged = await client.PostAsync($"{endpoint}/clips/{file.Hash}", content, cancellationToken);
                    await EnsureSuccessAsync(staged, cancellationToken);
                }
                // This small request is the only operation that makes any clip visible.
                using var commit = await client.PostAsync($"{endpoint}/commit", null, cancellationToken);
                await EnsureSuccessAsync(commit, cancellationToken);
                var committed = await commit.Content.ReadFromJsonAsync<BatchStatus>(cancellationToken);
                if (committed?.Committed != true)
                    throw new HttpRequestException("A szerver nem igazolta vissza a teljes csomag mentését.");
                return;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error) when (IsTransient(error))
            {
                cancellationToken.ThrowIfCancellationRequested();
                // COMMIT may have succeeded even if its response was lost.
                try
                {
                    var hashes = await serverHashes.GetUploadedHashesAsync(serverUrl, cancellationToken);
                    if (orderedFiles.All(file => hashes.Contains(file.Hash))) return;
                }
                catch (Exception checkError) when (IsTransient(checkError) && !cancellationToken.IsCancellationRequested) { }
                if (attempt >= 3)
                    throw new HttpRequestException("A teljes csomag feltöltését három próbálkozás után sem sikerült visszaigazolni. " +
                        "Részcsomagot nem teszünk közzé; az exportok megmaradtak. " + error.Message, error);
                await Task.Delay(TimeSpan.FromSeconds(attempt * 2), cancellationToken);
                // Reopening the same batch returns its persisted received-file list.
            }
        }
    }

    private static string CreateStableBatchId(BatchManifest manifest)
    {
        var canonicalJson = JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web));
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(canonicalJson));
        var hex = Convert.ToHexString(digest).ToLowerInvariant();
        return $"{hex[..8]}-{hex[8..12]}-{hex[12..16]}-{hex[16..20]}-{hex[20..32]}";
    }

    private static bool IsTransient(Exception error) => error is OperationCanceledException or TimeoutException ||
        error is HttpRequestException http && (http.StatusCode is null or HttpStatusCode.Conflict or
            HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)http.StatusCode >= 500);

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (body.Length > 500) body = body[..500] + "…";
        throw new HttpRequestException($"HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {body}", null, response.StatusCode);
    }
}
