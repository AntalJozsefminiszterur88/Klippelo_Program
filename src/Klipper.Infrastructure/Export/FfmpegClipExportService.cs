using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Media;

namespace Klipper.Infrastructure.Export;

public sealed class FfmpegClipExportService(
    IHashService hashService,
    IServerHashService serverHashService,
    IClipUploadService uploadService) : IClipExportService
{
    private const string ExportVideosDirectoryName = "Export videok";

    private readonly SemaphoreSlim exportLock = new(1, 1);

    public async Task<ClipExportResult> ExportAsync(
        ClipExportRequest request,
        CancellationToken cancellationToken = default,
        IProgress<ClipExportProgress>? progress = null)
    {
        await exportLock.WaitAsync(cancellationToken);
        try { return await ExportCoreAsync(request, cancellationToken, progress); }
        finally { exportLock.Release(); }
    }

    private async Task<ClipExportResult> ExportCoreAsync(
        ClipExportRequest request,
        CancellationToken cancellationToken,
        IProgress<ClipExportProgress>? progress)
    {
        var totalClips = request.Clips.Count;
        progress?.Report(new ClipExportProgress(
            "preparing", "A kliplista és a szerver állapotának ellenőrzése…", 1, 0, totalClips));
        // A videók SOHA ne a program forrásmappájába kerüljenek: nagyok, és a
        // sikertelen feltöltések ott halmozódnának a repóban. A beállításokból
        // jövő ExportRootPath a mérvadó; ha üres, a rendszer temp mappája.
        var exportRootPath = string.IsNullOrWhiteSpace(request.ExportRootPath)
            ? Path.Combine(Path.GetTempPath(), ExportVideosDirectoryName)
            : Path.Combine(request.ExportRootPath, ExportVideosDirectoryName);
        Directory.CreateDirectory(exportRootPath);

        var messages = new List<string>();
        IReadOnlySet<string> serverHashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (request.SkipServerUploadedCheck)
        {
            messages.Add("Kényszerített export: a szerver hash ellenőrzés ki lett hagyva.");
        }
        else
        {
            serverHashes = await serverHashService.GetUploadedHashesAsync(
                request.ServerUrl,
                cancellationToken);
        }
        progress?.Report(new ClipExportProgress(
            "preparing", "A videók előkészítése a rendereléshez…", 5, 0, totalClips));
        var exportedCount = 0;
        var uploadedCount = 0;
        var pendingUploads = new List<ClipUploadFile>();
        var alreadyUploadedCount = 0;
        var failedCount = 0;

        var confirmedHashes = new HashSet<string>(serverHashes, StringComparer.OrdinalIgnoreCase);
        for (var clipIndex = 0; clipIndex < totalClips; clipIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var namedClip = request.Clips[clipIndex];
            var clip = namedClip.Clip;
            var itemNumber = clipIndex + 1;
            progress?.Report(new ClipExportProgress(
                "hashing",
                $"{itemNumber}/{totalClips} – ellenőrzés: {namedClip.CustomName}",
                5 + (clipIndex * 40 / Math.Max(1, totalClips)),
                clipIndex,
                totalClips));
            string? hash;
            try { hash = await hashService.ComputeHashAsync(clip.FullPath, cancellationToken); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                failedCount++;
                messages.Add($"HASH HIBA: {clip.FileName} ({ex.Message})");
                continue;
            }
            if (string.IsNullOrWhiteSpace(hash))
            {
                failedCount++;
                messages.Add($"HASH HIBA: {clip.FileName}");
                continue;
            }

            if (!request.SkipServerUploadedCheck && confirmedHashes.Contains(hash))
            {
                alreadyUploadedCount++;
                // messages.Add($"SKIP: {clip.FileName} mar fenn van a szerveren.");
                progress?.Report(new ClipExportProgress(
                    "rendering",
                    $"{itemNumber}/{totalClips} – már fent van, kihagyva: {namedClip.CustomName}",
                    5 + (itemNumber * 40 / Math.Max(1, totalClips)),
                    itemNumber,
                    totalClips));
                continue;
            }

            var plan = SingleClipExporter.Prepare(namedClip, hash, exportRootPath, request.ServerUrl);
            try
            {
                progress?.Report(new ClipExportProgress(
                    "rendering", $"{itemNumber}/{totalClips} – {plan.StageMessage}",
                    5 + (clipIndex * 40 / Math.Max(1, totalClips)), clipIndex, totalClips));
                try
                {
                    await SingleClipExporter.RenderAsync(plan, cancellationToken);
                }
                catch (MediaProcessException exception)
                {
                    failedCount++;
                    messages.Add($"FFMPEG HIBA: {clip.FileName} ({exception.Message})");
                    continue;
                }
                messages.Add(plan.ResultMessage);
                exportedCount++;

                if (!string.IsNullOrWhiteSpace(request.ServerUrl))
                {
                    pendingUploads.Add(new ClipUploadFile(plan.TargetPath, hash, namedClip.CustomName,
                        namedClip.UploaderTagId, namedClip.SubjectTagId));
                    confirmedHashes.Add(hash);
                }
                progress?.Report(new ClipExportProgress(
                    "rendering",
                    $"{itemNumber}/{totalClips} – render kész: {namedClip.CustomName}",
                    5 + (itemNumber * 40 / Math.Max(1, totalClips)),
                    itemNumber,
                    totalClips));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failedCount++;
                messages.Add($"FÁJL HIBA: {clip.FileName} ({exception.Message})");
            }
            catch (Exception exception) when (exception is InvalidOperationException)
            {
                failedCount++;
                messages.Add($"FFMPEG NEM EROHETO EL: {exception.Message}");
                break;
            }
        }


        var uploadResult = await BatchExportUploader.UploadAsync(uploadService, request.ServerUrl,
            pendingUploads, failedCount, messages, progress, cancellationToken);
        uploadedCount = uploadResult.UploadedCount;
        failedCount += uploadResult.FailedCount;

        if (alreadyUploadedCount > 0)
        {
            messages.Add($"{alreadyUploadedCount} klip mar fent van a szerveren, ezeket kihagytuk.");
        }

        progress?.Report(new ClipExportProgress(
            failedCount == 0 ? "completed" : "failed",
            failedCount == 0 ? "A renderelés és feltöltés elkészült." : $"A művelet {failedCount} hibával fejeződött be.",
            100,
            totalClips,
            totalClips));

        return new ClipExportResult(
            RequestedCount: request.Clips.Count,
            ExportedCount: exportedCount,
            AlreadyUploadedCount: alreadyUploadedCount,
            FailedCount: failedCount,
            FinalExportRootPath: exportRootPath,
            Messages: messages,
            UploadedCount: uploadedCount);
    }

}
