using System.Globalization;
using Klipper.Core.Models;
using Klipper.Core.Utilities;
using Klipper.Infrastructure.Media;

namespace Klipper.Infrastructure.Export;

internal sealed record ClipRenderPlan(NamedClip Clip, string Hash, string TargetPath,
    string SanitizedName, bool ReuseExisting, bool KeepReceipt)
{
    public string StageMessage => ReuseExisting
        ? $"a kész render újrafelhasználása: {Clip.CustomName}"
        : $"renderelés: {Clip.CustomName}";
    public string ResultMessage => ReuseExisting
        ? $"ÚJRAFELHASZNÁLÁS: {Path.GetFileName(TargetPath)} (korábban elkészült export)"
        : $"EXPORT: {Clip.Clip.FileName} -> {Path.GetFileName(TargetPath)}";
}

internal static class SingleClipExporter
{
    public static ClipRenderPlan Prepare(NamedClip namedClip, string hash, string exportRootPath, string serverUrl)
    {
        var clip = namedClip.Clip;
        var exportDirectory = string.IsNullOrWhiteSpace(clip.DirectoryRelativePath)
            ? exportRootPath
            : Path.Combine(exportRootPath, clip.DirectoryRelativePath);

        Directory.CreateDirectory(exportDirectory);

        var sanitizedName = ClipNameSanitizer.Sanitize(namedClip.CustomName, clip.FileName);
        var reusablePath = string.IsNullOrWhiteSpace(serverUrl)
            ? null : PendingExportStore.Find(exportDirectory, clip, hash, sanitizedName);
        var targetPath = reusablePath ?? GetUniquePath(exportDirectory, sanitizedName);
        return new ClipRenderPlan(namedClip, hash, targetPath, sanitizedName,
            reusablePath is not null, !string.IsNullOrWhiteSpace(serverUrl));
    }

    public static async Task RenderAsync(ClipRenderPlan plan, CancellationToken cancellationToken)
    {
        if (plan.ReuseExisting) return;
        var creationTime = plan.Clip.Clip.ModifiedAtUtc.UtcDateTime.ToString(
            "yyyy-MM-ddTHH:mm:ssZ",
            CultureInfo.InvariantCulture);

        var arguments = new[]
        {
            "-i", plan.Clip.Clip.FullPath,
            "-c", "copy",
            "-metadata", $"creation_time={creationTime}",
            "-metadata", $"comment=UMKGL_HASH:{plan.Hash}",
            "-movflags", "+faststart",
            "-y", plan.TargetPath
        };


        try
        {
            await MediaProcessRunner.RunAsync("ffmpeg", arguments, cancellationToken);
        }
        catch
        {
            File.Delete(plan.TargetPath);
            throw;
        }
        if (plan.KeepReceipt)
            PendingExportStore.Save(plan.TargetPath, plan.Clip.Clip, plan.Hash, plan.SanitizedName);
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
