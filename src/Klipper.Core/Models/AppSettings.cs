namespace Klipper.Core.Models;

public sealed record AppSettings(
    string SourceRootPath,
    string ExportRootPath,
    string ServerUrl)
{
    public static AppSettings Empty { get; } = new(
        SourceRootPath: string.Empty,
        ExportRootPath: string.Empty,
        ServerUrl: "https://umkgl.duckdns.org");
}
