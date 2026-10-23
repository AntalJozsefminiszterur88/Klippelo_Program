using System.Security.Cryptography;
using System.Text;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Media;

public sealed class FfmpegClipThumbnailService(AppDataPaths appDataPaths) : IClipThumbnailService
{
    // Bound decoder CPU/memory use, and avoid rendering the same cache entry twice.
    private readonly SemaphoreSlim workers = new(2, 2);
    private readonly SemaphoreSlim[] entryGates = Enumerable.Range(0, 64)
        .Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    private string GetTargetPath(ClipFile clip)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{clip.FullPath}|{clip.ContentVersion}")));
        return Path.Combine(appDataPaths.ThumbnailDirectoryPath, key + ".jpg");
    }

    private SemaphoreSlim GetGate(string path) =>
        entryGates[(uint)StringComparer.Ordinal.GetHashCode(path) % entryGates.Length];

    public async Task InvalidateAsync(ClipFile clip, CancellationToken cancellationToken = default)
    {
        var path = GetTargetPath(clip);
        var gate = GetGate(path);
        await gate.WaitAsync(cancellationToken);
        try { if (File.Exists(path)) File.Delete(path); }
        finally { gate.Release(); }
    }

    public async Task<string?> GetThumbnailPathAsync(ClipFile clip, CancellationToken cancellationToken = default)
    {
        appDataPaths.EnsureCreated();
        var targetPath = GetTargetPath(clip);
        var gate = GetGate(targetPath);
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0) return targetPath;
            await workers.WaitAsync(cancellationToken);
            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp.jpg";
            try
            {
                await MediaProcessRunner.RunAsync("ffmpeg", [
                    "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-threads", "1", "-i", clip.FullPath,
                    "-vf", "thumbnail,scale=960:-1", "-threads", "1", "-frames:v", "1", tempPath
                ], cancellationToken);
                if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) return null;
                File.Move(tempPath, targetPath, overwrite: true);
                return targetPath;
            }
            catch (InvalidOperationException) { return null; }
            finally
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                workers.Release();
            }
        }
        finally { gate.Release(); }
    }
}
