using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Core.Utilities;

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
        CancellationToken cancellationToken = default)
    {
        await exportLock.WaitAsync(cancellationToken);
        try { return await ExportCoreAsync(request, cancellationToken); }
        finally { exportLock.Release(); }
    }

    private async Task<ClipExportResult> ExportCoreAsync(
        ClipExportRequest request,
        CancellationToken cancellationToken = default)
    {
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
        var exportedCount = 0;
        var uploadedCount = 0;
        var pendingUploads = new List<ClipUploadFile>();
        var alreadyUploadedCount = 0;
        var failedCount = 0;

        var confirmedHashes = new HashSet<string>(serverHashes, StringComparer.OrdinalIgnoreCase);
        foreach (var namedClip in request.Clips)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var clip = namedClip.Clip;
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
                continue;
            }

            var exportDirectory = string.IsNullOrWhiteSpace(clip.DirectoryRelativePath)
                ? exportRootPath
                : Path.Combine(exportRootPath, clip.DirectoryRelativePath);

            Directory.CreateDirectory(exportDirectory);

            var sanitizedName = ClipNameSanitizer.Sanitize(namedClip.CustomName, clip.FileName);
            var reusablePath = string.IsNullOrWhiteSpace(request.ServerUrl)
                ? null : PendingExportStore.Find(exportDirectory, clip, hash, sanitizedName);
            var targetPath = reusablePath ?? GetUniquePath(exportDirectory, sanitizedName);
            var creationTime = clip.ModifiedAtUtc.UtcDateTime.ToString(
                "yyyy-MM-ddTHH:mm:ssZ",
                CultureInfo.InvariantCulture);

            var arguments = new[]
            {
                "-i", clip.FullPath,
                "-c", "copy",
                "-metadata", $"creation_time={creationTime}",
                "-metadata", $"comment=UMKGL_HASH:{hash}",
                "-movflags", "+faststart",
                "-y", targetPath
            };

            var startInfo = new ProcessStartInfo
            {
                FileName = "ffmpeg",
                RedirectStandardError = true,
                RedirectStandardOutput = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };

            foreach (var argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            try
            {
                if (reusablePath is null)
                {
                    using var process = Process.Start(startInfo)
                        ?? throw new InvalidOperationException("Az ffmpeg folyamat nem indult el.");
                    var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                    var standardOutputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
                    try
                    {
                        await process.WaitForExitAsync(cancellationToken);
                        await standardOutputTask;
                        var standardError = await standardErrorTask;
                        if (process.ExitCode != 0)
                        {
                            failedCount++;
                            messages.Add($"FFMPEG HIBA: {clip.FileName} ({standardError.Trim()})");
                            File.Delete(targetPath);
                            continue;
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        if (!process.HasExited) process.Kill(entireProcessTree: true);
                        await process.WaitForExitAsync(CancellationToken.None);
                        File.Delete(targetPath);
                        throw;
                    }
                    if (!string.IsNullOrWhiteSpace(request.ServerUrl))
                        PendingExportStore.Save(targetPath, clip, hash, sanitizedName);
                    messages.Add($"EXPORT: {clip.FileName} -> {Path.GetFileName(targetPath)}");
                }
                else
                {
                    messages.Add($"ÚJRAFELHASZNÁLÁS: {Path.GetFileName(targetPath)} (korábban elkészült export)");
                }
                exportedCount++;

                if (!string.IsNullOrWhiteSpace(request.ServerUrl))
                {
                    pendingUploads.Add(new ClipUploadFile(targetPath, hash, namedClip.CustomName,
                        namedClip.UploaderTagId, namedClip.SubjectTagId));
                    confirmedHashes.Add(hash);
                }
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                failedCount++;
                messages.Add($"FÁJL HIBA: {clip.FileName} ({exception.Message})");
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                failedCount++;
                messages.Add($"FFMPEG NEM EROHETO EL: {exception.Message}");
                break;
            }
        }


        // Never start a remote batch unless every requested new clip exported.
        if (pendingUploads.Count > 0 && failedCount == 0)
        {
            try
            {
                await uploadService.UploadAsync(request.ServerUrl, pendingUploads, cancellationToken);
                uploadedCount = pendingUploads.Count;
                messages.Add($"CSOMAG FELTÖLTVE: mind a(z) {uploadedCount} klip sikeresen mentve a szerveren.");
                foreach (var file in pendingUploads)
                {
                    try { PendingExportStore.Delete(file.FilePath); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    { messages.Add($"TAKARÍTÁS: {file.FilePath} ({ex.Message})"); }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TimeoutException or IOException or System.Text.Json.JsonException)
            {
                failedCount += pendingUploads.Count;
                messages.Add($"CSOMAG HIBA: {ex.Message} Az exportok megmaradtak; újrapróbálhatod a teljes csomagot.");
            }
        }
        else if (pendingUploads.Count > 0)
        {
            messages.Add("CSOMAG MEGSZAKÍTVA: nem készült el minden export, ezért egyetlen klip feltöltését sem indítottuk el.");
        }


        if (alreadyUploadedCount > 0)
        {
            messages.Add($"{alreadyUploadedCount} klip mar fent van a szerveren, ezeket kihagytuk.");
        }

        return new ClipExportResult(
            RequestedCount: request.Clips.Count,
            ExportedCount: exportedCount,
            AlreadyUploadedCount: alreadyUploadedCount,
            FailedCount: failedCount,
            FinalExportRootPath: exportRootPath,
            Messages: messages,
            UploadedCount: uploadedCount);
    }

    private static string GetUniquePath(string directoryPath, string fileName)
    {
        var targetPath = Path.Combine(directoryPath, fileName);
        if (!File.Exists(targetPath))
        {
            return targetPath;
        }

        var extension = Path.GetExtension(fileName);
        var baseName = Path.GetFileNameWithoutExtension(fileName);
        var counter = 1;

        while (File.Exists(targetPath))
        {
            targetPath = Path.Combine(directoryPath, $"{baseName}_{counter}{extension}");
            counter++;
        }

        return targetPath;
    }
}
