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
    HttpClient httpClient) : IClipExportService
{
    private const string ExportVideosDirectoryName = "Export videok";

    public async Task<ClipExportResult> ExportAsync(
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
        var alreadyUploadedCount = 0;
        var failedCount = 0;

        foreach (var namedClip in request.Clips)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var clip = namedClip.Clip;
            var hash = await hashService.ComputeHashAsync(clip.FullPath, cancellationToken);
            if (string.IsNullOrWhiteSpace(hash))
            {
                failedCount++;
                messages.Add($"HASH HIBA: {clip.FileName}");
                continue;
            }

            if (!request.SkipServerUploadedCheck && serverHashes.Contains(hash))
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
            var targetPath = GetUniquePath(exportDirectory, sanitizedName);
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
                using var process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("Az ffmpeg folyamat nem indult el.");

                var standardErrorTask = process.StandardError.ReadToEndAsync(cancellationToken);
                await process.WaitForExitAsync(cancellationToken);
                var standardError = await standardErrorTask;

                if (process.ExitCode == 0)
                {
                    exportedCount++;
                    messages.Add($"EXPORT: {clip.FileName} -> {Path.GetFileName(targetPath)}");

                    if (!string.IsNullOrWhiteSpace(request.ServerUrl))
                    {
                        try 
                        {
                            var uploadSuccess = await UploadToServerAsync(
                                request.ServerUrl,
                                targetPath,
                                namedClip.UploaderTagId,
                                namedClip.SubjectTagId,
                                cancellationToken);

                            if (uploadSuccess)
                            {
                                messages.Add($"UPLOAD: {clip.FileName} sikeresen feltoltve.");
                                try { File.Delete(targetPath); } catch { /* ignore cleanup errors */ }
                            }
                            else
                            {
                                messages.Add($"UPLOAD HIBA: {clip.FileName} feltoltese sikertelen.");
                            }
                        }
                        catch (Exception ex)
                        {
                            messages.Add($"UPLOAD HIBA: {clip.FileName} ({ex.Message})");
                        }
                    }
                }
                else
                {
                    failedCount++;
                    messages.Add($"FFMPEG HIBA: {clip.FileName} ({standardError.Trim()})");
                }
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                failedCount++;
                messages.Add($"FFMPEG NEM EROHETO EL: {exception.Message}");
                break;
            }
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
            Messages: messages);
    }

    private async Task<bool> UploadToServerAsync(
        string serverUrl,
        string filePath,
        int? uploaderTagId,
        int? subjectTagId,
        CancellationToken cancellationToken)
    {
        var endpoint = $"{serverUrl.TrimEnd('/')}/upload";
        
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint);
        using var content = new MultipartFormDataContent();
        
        // Use a using block for the file stream to ensure it is closed after upload
        using var fileStream = File.OpenRead(filePath);
        using var fileContent = new StreamContent(fileStream);
        content.Add(fileContent, "videos", Path.GetFileName(filePath));

        var tags = new List<int>();
        if (uploaderTagId.HasValue) tags.Add(uploaderTagId.Value);
        if (subjectTagId.HasValue) tags.Add(subjectTagId.Value);

        if (tags.Count > 0)
        {
            content.Add(new StringContent($"[{string.Join(",", tags)}]"), "tags");
        }

        request.Content = content;
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "INTERNAL_BYPASS");

        using var response = await httpClient.SendAsync(request, cancellationToken);
        
        if (!response.IsSuccessStatusCode)
        {
            var errorBody = await response.Content.ReadAsStringAsync(cancellationToken);
            Debug.WriteLine($"Upload failed: {response.StatusCode} - {errorBody}");
        }
        
        return response.IsSuccessStatusCode;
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
