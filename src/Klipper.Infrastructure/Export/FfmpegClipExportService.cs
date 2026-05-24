using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Core.Utilities;

namespace Klipper.Infrastructure.Export;

public sealed class FfmpegClipExportService(
    IHashService hashService,
    IServerHashService serverHashService) : IClipExportService
{
    private const string ExportVideosDirectoryName = "Export videok";

    public async Task<ClipExportResult> ExportAsync(
        ClipExportRequest request,
        CancellationToken cancellationToken = default)
    {
        var exportRootPath = Path.Combine(request.ExportRootPath, ExportVideosDirectoryName);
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
                messages.Add($"SKIP: {clip.FileName} mar fenn van a szerveren.");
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

        return new ClipExportResult(
            RequestedCount: request.Clips.Count,
            ExportedCount: exportedCount,
            AlreadyUploadedCount: alreadyUploadedCount,
            FailedCount: failedCount,
            FinalExportRootPath: exportRootPath,
            Messages: messages);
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
