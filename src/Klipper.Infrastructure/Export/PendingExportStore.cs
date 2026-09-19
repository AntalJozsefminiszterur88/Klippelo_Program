using System.Text.Json;
using Klipper.Core.Models;

namespace Klipper.Infrastructure.Export;

// A receipt is written only after ffmpeg has finished successfully. Unfinished
// or externally changed exports must never be reused for an upload.
internal static class PendingExportStore
{
    private const string Suffix = ".klipper.json";
    private sealed record Receipt(string SourcePath, long SourceSize, long SourceModified,
        string Hash, string Name, long ExportSize, long ExportModified);

    public static string? Find(string directory, ClipFile clip, string hash, string name)
    {
        foreach (var receiptPath in Directory.EnumerateFiles(directory, "*" + Suffix))
        {
            try
            {
                var receipt = JsonSerializer.Deserialize<Receipt>(File.ReadAllText(receiptPath));
                var path = receiptPath[..^Suffix.Length];
                var info = new FileInfo(path);
                if (receipt is not null && receipt.SourcePath == clip.FullPath &&
                    receipt.SourceSize == clip.SizeBytes && receipt.SourceModified == clip.ModifiedAtUtc.UtcTicks &&
                    receipt.Hash == hash && receipt.Name == name && info.Exists && info.Length > 0 &&
                    receipt.ExportSize == info.Length && receipt.ExportModified == info.LastWriteTimeUtc.Ticks)
                    return path;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return null;
    }

    public static void Save(string path, ClipFile clip, string hash, string name)
    {
        var info = new FileInfo(path);
        var receipt = new Receipt(clip.FullPath, clip.SizeBytes, clip.ModifiedAtUtc.UtcTicks,
            hash, name, info.Length, info.LastWriteTimeUtc.Ticks);
        File.WriteAllText(path + Suffix, JsonSerializer.Serialize(receipt));
    }

    public static void Delete(string path)
    {
        File.Delete(path);
        File.Delete(path + Suffix);
    }
}
