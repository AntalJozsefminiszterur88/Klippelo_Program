using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Media;

public sealed class FfmpegClipThumbnailService(AppDataPaths appDataPaths) : IClipThumbnailService
{
    public async Task<string?> GetThumbnailPathAsync(ClipFile clip, CancellationToken cancellationToken = default)
    {
        appDataPaths.EnsureCreated();

        var fileName = BuildCacheKey(clip);
        var targetPath = Path.Combine(appDataPaths.ThumbnailDirectoryPath, $"{fileName}.jpg");

        if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
        {
            return targetPath;
        }

        var startInfo = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        var arguments = new[]
        {
            "-y",
            "-i", clip.FullPath,
            "-vf", "thumbnail,scale=960:-1",
            "-frames:v", "1",
            targetPath
        };

        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Az ffmpeg thumbnail folyamat nem indult el.");

            await process.WaitForExitAsync(cancellationToken);
            if (process.ExitCode != 0)
            {
                DeleteIfExists(targetPath);
                return null;
            }

            return File.Exists(targetPath) ? targetPath : null;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            DeleteIfExists(targetPath);
            return null;
        }
    }

    private static string BuildCacheKey(ClipFile clip)
    {
        var payload = $"{clip.FullPath}|{clip.ModifiedAtUtc.UtcTicks}|{clip.SizeBytes}";
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static void DeleteIfExists(string path)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch
        {
        }
    }
}
