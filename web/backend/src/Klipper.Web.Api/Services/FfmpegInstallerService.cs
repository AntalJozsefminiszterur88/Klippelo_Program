using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.Utilities;
using Klipper.Web.Api.Contracts;

namespace Klipper.Web.Api.Services;

public sealed class FfmpegInstallerService(
    IHttpClientFactory httpClientFactory,
    AppDataPaths appDataPaths,
    ILogger<FfmpegInstallerService> logger)
{
    public const string HttpClientName = "ffmpeg-installer";

    private static readonly string[] WindowsDownloadUrls =
    [
        "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-win64-gpl.zip",
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
    ];

    private readonly SemaphoreSlim _installLock = new(1, 1);

    public FfmpegStatusDto GetStatus()
    {
        var ffmpegPath = MediaBinaryResolver.Resolve("ffmpeg", appDataPaths);
        var ffprobePath = MediaBinaryResolver.Resolve("ffprobe", appDataPaths);
        var managedDir = MediaBinaryResolver.GetManagedFfmpegDirectory(appDataPaths);

        return new FfmpegStatusDto(
            IsAvailable: ffmpegPath is not null && ffprobePath is not null,
            FfmpegPath: ffmpegPath,
            FfprobePath: ffprobePath,
            ManagedDirectory: managedDir);
    }

    public async Task<FfmpegStatusDto> InstallAsync(CancellationToken cancellationToken = default)
    {
        await _installLock.WaitAsync(cancellationToken);
        try
        {
            var existing = GetStatus();
            if (existing.IsAvailable)
            {
                return existing;
            }

            if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            {
                throw new PlatformNotSupportedException(
                    "Az automatikus FFmpeg telepítő jelenleg Windows és Linux rendszereken támogatott.");
            }

            var managedDir = MediaBinaryResolver.GetManagedFfmpegDirectory(appDataPaths);
            Directory.CreateDirectory(managedDir);

            var stagingDir = Path.Combine(appDataPaths.RootDirectory, "tools", $".ffmpeg-staging-{Guid.NewGuid():N}");
            Directory.CreateDirectory(stagingDir);

            try
            {
                if (OperatingSystem.IsWindows())
                {
                    await InstallWindowsAsync(stagingDir, managedDir, cancellationToken);
                }
                else
                {
                    await InstallLinuxAsync(stagingDir, managedDir, cancellationToken);
                }

                var updated = GetStatus();
                if (!updated.IsAvailable || updated.FfmpegPath is null || updated.FfprobePath is null)
                {
                    throw new InvalidOperationException(
                        "Az FFmpeg letöltése befejeződött, de az ffmpeg/ffprobe binárisok nem találhatók.");
                }

                await MediaProcessRunner.RunAsync(updated.FfmpegPath, ["-version"], cancellationToken);
                await MediaProcessRunner.RunAsync(updated.FfprobePath, ["-version"], cancellationToken);
                return updated;
            }
            finally
            {
                TryDeleteDirectory(stagingDir);
            }
        }
        finally
        {
            _installLock.Release();
        }
    }

    private async Task InstallWindowsAsync(string stagingDir, string managedDir, CancellationToken cancellationToken)
    {
        var archivePath = Path.Combine(stagingDir, "ffmpeg-win64.zip");
        await DownloadFirstAvailableAsync(WindowsDownloadUrls, archivePath, cancellationToken);

        using var archive = ZipFile.OpenRead(archivePath);
        ExtractBinaryFromZip(archive, "ffmpeg.exe", Path.Combine(managedDir, "ffmpeg.exe"));
        ExtractBinaryFromZip(archive, "ffprobe.exe", Path.Combine(managedDir, "ffprobe.exe"));
    }

    private async Task InstallLinuxAsync(string stagingDir, string managedDir, CancellationToken cancellationToken)
    {
        var url = RuntimeInformation.OSArchitecture == Architecture.Arm64
            ? "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linuxarm64-gpl.tar.xz"
            : "https://github.com/BtbN/FFmpeg-Builds/releases/download/latest/ffmpeg-master-latest-linux64-gpl.tar.xz";

        var archivePath = Path.Combine(stagingDir, "ffmpeg-linux.tar.xz");
        var extractDir = Path.Combine(stagingDir, "extract");
        Directory.CreateDirectory(extractDir);

        await DownloadFirstAvailableAsync([url], archivePath, cancellationToken);
        await ExtractTarXzAsync(archivePath, extractDir, cancellationToken);

        CopyExtractedLinuxBinary(extractDir, "ffmpeg", Path.Combine(managedDir, "ffmpeg"));
        CopyExtractedLinuxBinary(extractDir, "ffprobe", Path.Combine(managedDir, "ffprobe"));
    }

    private async Task DownloadFirstAvailableAsync(
        IReadOnlyList<string> urls,
        string destinationPath,
        CancellationToken cancellationToken)
    {
        Exception? lastError = null;
        var client = httpClientFactory.CreateClient(HttpClientName);

        foreach (var url in urls)
        {
            try
            {
                logger.LogInformation("FFmpeg letöltése innen: {Url}", url);
                using var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
                response.EnsureSuccessStatusCode();

                await using var sourceStream = await response.Content.ReadAsStreamAsync(cancellationToken);
                await using var targetStream = File.Create(destinationPath);
                await sourceStream.CopyToAsync(targetStream, cancellationToken);
                return;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                lastError = ex;
                logger.LogWarning(ex, "Sikertelen FFmpeg letöltés: {Url}", url);
            }
        }

        throw new InvalidOperationException(
            $"Nem sikerült letölteni az FFmpeg csomagot: {lastError?.Message ?? "ismeretlen hiba"}",
            lastError);
    }

    private static void ExtractBinaryFromZip(ZipArchive archive, string executableName, string destinationPath)
    {
        var entry = archive.Entries.FirstOrDefault(item =>
            string.Equals(Path.GetFileName(item.FullName), executableName, StringComparison.OrdinalIgnoreCase));

        if (entry is null)
        {
            throw new InvalidOperationException($"A letöltött FFmpeg archívum nem tartalmazza a(z) {executableName} fájlt.");
        }

        entry.ExtractToFile(destinationPath, overwrite: true);
    }

    private static async Task ExtractTarXzAsync(string archivePath, string extractDir, CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo("tar")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("-xf");
        startInfo.ArgumentList.Add(archivePath);
        startInfo.ArgumentList.Add("-C");
        startInfo.ArgumentList.Add(extractDir);

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Nem sikerült elindítani a 'tar' kicsomagolót.");

        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var stderr = await stderrTask;

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Nem sikerült kicsomagolni az FFmpeg archívumot (tar kilépési kód: {process.ExitCode}): {stderr.Trim()}");
        }
    }

    private static void CopyExtractedLinuxBinary(string extractDir, string executableName, string destinationPath)
    {
        var source = Directory
            .EnumerateFiles(extractDir, executableName, SearchOption.AllDirectories)
            .FirstOrDefault();

        if (source is null)
        {
            throw new InvalidOperationException($"A kicsomagolt FFmpeg archívumban nem található a(z) {executableName} fájl.");
        }

        File.Copy(source, destinationPath, overwrite: true);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                destinationPath,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch
        {
            // Legyen best-effort a temp könyvtár törlése.
        }
    }
}
