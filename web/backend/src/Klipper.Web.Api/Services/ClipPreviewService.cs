using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Web.Api.Services;

public sealed class ClipPreviewService(AppDataPaths appDataPaths)
{
    private readonly SemaphoreSlim workers = new(2, 2);
    private readonly SemaphoreSlim[] gates = Enumerable.Range(0, 64)
        .Select(_ => new SemaphoreSlim(1, 1)).ToArray();

    public async Task<string> GetPreviewPathAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        // MP4 + Opus needs decoder pre-roll when seeking. Use AAC for browser
        // previews, keeping the original video packets and relative timestamps.
        if (Path.GetExtension(sourcePath).ToLowerInvariant() is not (".mp4" or ".m4v" or ".mov"))
            return sourcePath;

        var source = new FileInfo(sourcePath);
        var version = $"{source.FullName}|{source.LastWriteTimeUtc.Ticks}|{source.Length}|{source.CreationTimeUtc.Ticks}";
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(version)));
        var directory = Path.Combine(appDataPaths.RootDirectory, "previews-v1");
        var targetPath = Path.Combine(directory, key + ".mp4");
        var gate = gates[(uint)StringComparer.Ordinal.GetHashCode(key) % gates.Length];
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0) return targetPath;
            await workers.WaitAsync(cancellationToken);
            var tempPath = targetPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var probe = await MediaProcessRunner.RunAsync("ffprobe", [
                    "-v", "error", "-select_streams", "a:0", "-show_entries", "stream=codec_name",
                    "-of", "json", sourcePath
                ], cancellationToken);
                using var document = JsonDocument.Parse(probe);
                var streams = document.RootElement.GetProperty("streams");
                if (streams.GetArrayLength() == 0 || streams[0].GetProperty("codec_name").GetString() != "opus")
                    return sourcePath;

                Directory.CreateDirectory(directory);
                await MediaProcessRunner.RunAsync("ffmpeg", [
                    "-hide_banner", "-loglevel", "error", "-nostdin", "-y", "-i", sourcePath,
                    "-map", "0:v:0", "-map", "0:a:0", "-c:v", "copy", "-c:a", "aac", "-b:a", "192k",
                    "-movflags", "+faststart", "-f", "mp4", tempPath
                ], cancellationToken);
                if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0)
                    throw new InvalidOperationException("Nem sikerült elkészíteni a klip előnézetét.");

                // Never serve a partially written MP4, including concurrent range requests.
                File.Move(tempPath, targetPath, overwrite: true);
                TrimCache(directory);
                return targetPath;
            }
            finally
            {
                try { File.Delete(tempPath); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                workers.Release();
            }
        }
        finally { gate.Release(); }
    }

    private static void TrimCache(string directory)
    {
        // Keep recent previews available to in-flight range requests. The disk
        // budget is best effort; a session's recent files may temporarily exceed it.
        try
        {
            var files = new DirectoryInfo(directory).GetFiles("*.mp4").OrderBy(f => f.LastWriteTimeUtc).ToArray();
            var total = files.Sum(f => f.Length);
            foreach (var file in files)
            {
                if (total <= 2L * 1024 * 1024 * 1024) break;
                if (file.LastWriteTimeUtc > DateTime.UtcNow.AddMinutes(-30)) continue;
                var length = file.Length;
                file.Delete();
                total -= length;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
