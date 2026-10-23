using Klipper.Core.Abstractions;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Export;

internal sealed record BatchExportUploadResult(int UploadedCount, int FailedCount);

internal static class BatchExportUploader
{
    public static async Task<BatchExportUploadResult> UploadAsync(IClipUploadService uploadService,
        string serverUrl, IReadOnlyList<ClipUploadFile> files, int existingFailures, List<string> messages,
        IProgress<ClipExportProgress>? progress, CancellationToken cancellationToken)
    {
        var uploadedCount = 0;
        var failedCount = 0;
        // Never start a remote batch unless every requested new clip exported.
        if (files.Count > 0 && existingFailures == 0)
        {
            try
            {
                progress?.Report(new ClipExportProgress(
                    "uploading", $"0/{files.Count} – feltöltés előkészítése…", 45, 0, files.Count));
                var uploadProgress = progress is null
                    ? null
                    : new InlineProgress<ClipUploadProgress>(value =>
                    {
                        var ratio = value.TotalBytes <= 0
                            ? (double)value.CompletedFiles / Math.Max(1, value.TotalFiles)
                            : (double)value.UploadedBytes / value.TotalBytes;
                        progress.Report(new ClipExportProgress(
                            value.Phase,
                            value.Message,
                            45 + (int)Math.Round(Math.Clamp(ratio, 0, 1) * 50),
                            value.CompletedFiles,
                            value.TotalFiles));
                    });
                await uploadService.UploadAsync(serverUrl, files, cancellationToken, uploadProgress);
                uploadedCount = files.Count;
                messages.Add($"CSOMAG FELTÖLTVE: mind a(z) {uploadedCount} klip sikeresen mentve a szerveren.");
                foreach (var file in files)
                {
                    try { PendingExportStore.Delete(file.FilePath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { messages.Add($"TAKARÍTÁS: {file.FilePath} ({ex.Message})"); }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or IOException or System.Text.Json.JsonException)
            {
                failedCount += files.Count;
                messages.Add($"CSOMAG HIBA: {ex.Message} Az exportok megmaradtak; újrapróbálhatod a teljes csomagot.");
            }
        }
        else if (files.Count > 0)
        {
            messages.Add("CSOMAG MEGSZAKÍTVA: nem készült el minden export, ezért egyetlen klip feltöltését sem indítottuk el.");
        }


        return new BatchExportUploadResult(uploadedCount, failedCount);
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

}
