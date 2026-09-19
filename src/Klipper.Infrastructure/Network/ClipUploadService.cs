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
        CancellationToken cancellationToken = default,
        IProgress<ClipUploadProgress>? progress = null)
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
        var totalBytes = manifest.Clips.Sum(file => file.Size);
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
                if (status.Committed)
                {
                    progress?.Report(new ClipUploadProgress(
                        "completed", "A csomag már közzé van téve a szerveren.",
                        totalBytes, totalBytes, files.Count, files.Count));
                    return;
                }
                var received = new HashSet<string>(status.ReceivedHashes, StringComparer.OrdinalIgnoreCase);
                var uploadedBeforeCurrent = orderedFiles
                    .Where(file => received.Contains(file.Hash))
                    .Sum(file => new FileInfo(file.FilePath).Length);
                var completedFiles = received.Count(hash => orderedFiles.Any(file =>
                    string.Equals(file.Hash, hash, StringComparison.OrdinalIgnoreCase)));
                progress?.Report(new ClipUploadProgress(
                    "uploading",
                    $"{completedFiles}/{files.Count} fájl már a szerveren, a feltöltés folytatódik…",
                    uploadedBeforeCurrent,
                    totalBytes,
                    completedFiles,
                    files.Count));

                for (var fileIndex = 0; fileIndex < orderedFiles.Length; fileIndex++)
                {
                    var file = orderedFiles[fileIndex];
                    cancellationToken.ThrowIfCancellationRequested();
                    if (received.Contains(file.Hash)) continue;
                    var fileLength = new FileInfo(file.FilePath).Length;
                    var bytesBeforeFile = uploadedBeforeCurrent;
                    var displayIndex = fileIndex + 1;
                    progress?.Report(new ClipUploadProgress(
                        "uploading",
                        $"{displayIndex}/{files.Count} – feltöltés: {file.DisplayName}",
                        bytesBeforeFile,
                        totalBytes,
                        completedFiles,
                        files.Count));
                    using var content = new MultipartFormDataContent();
                    await using var stream = File.OpenRead(file.FilePath);
                    using var video = new ProgressStreamContent(stream, fileLength, bytes =>
                        progress?.Report(new ClipUploadProgress(
                            "uploading",
                            $"{displayIndex}/{files.Count} – feltöltés: {file.DisplayName}",
                            Math.Min(totalBytes, bytesBeforeFile + bytes),
                            totalBytes,
                            completedFiles,
                            files.Count)));
                    video.Headers.ContentType = new MediaTypeHeaderValue("video/mp4");
                    content.Add(video, "video", Path.GetFileName(file.FilePath));
                    using var staged = await client.PostAsync($"{endpoint}/clips/{file.Hash}", content, cancellationToken);
                    await EnsureSuccessAsync(staged, cancellationToken);
                    uploadedBeforeCurrent += fileLength;
                    completedFiles++;
                }
                // This small request is the only operation that makes any clip visible.
                progress?.Report(new ClipUploadProgress(
                    "publishing",
                    "A teljes csomag ellenőrzése és közzététele…",
                    totalBytes,
                    totalBytes,
                    files.Count,
                    files.Count));
                using var commit = await client.PostAsync($"{endpoint}/commit", null, cancellationToken);
                await EnsureSuccessAsync(commit, cancellationToken);
                var committed = await commit.Content.ReadFromJsonAsync<BatchStatus>(cancellationToken);
                if (committed?.Committed != true)
                    throw new HttpRequestException("A szerver nem igazolta vissza a teljes csomag mentését.");
                progress?.Report(new ClipUploadProgress(
                    "completed", "A teljes csomag sikeresen közzétéve.",
                    totalBytes, totalBytes, files.Count, files.Count));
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

    private sealed class ProgressStreamContent(
        Stream source,
        long length,
        Action<long> report) : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            CopyAsync(stream, CancellationToken.None);

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken) => CopyAsync(stream, cancellationToken);

        protected override bool TryComputeLength(out long computedLength)
        {
            computedLength = length;
            return true;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) source.Dispose();
            base.Dispose(disposing);
        }

        private async Task CopyAsync(Stream target, CancellationToken cancellationToken)
        {
            var buffer = new byte[128 * 1024];
            long copied = 0;
            while (true)
            {
                var read = await source.ReadAsync(buffer, cancellationToken);
                if (read == 0) break;
                await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                copied += read;
                report(copied);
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
