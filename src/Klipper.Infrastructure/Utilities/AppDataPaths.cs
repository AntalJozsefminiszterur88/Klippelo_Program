using System.Security.Cryptography;
using System.Text;

namespace Klipper.Infrastructure.Utilities;

public sealed class AppDataPaths
{
    private const string ApplicationDirectoryName = "Klipper";

    public AppDataPaths() : this(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ApplicationDirectoryName)) { }

    public AppDataPaths(string rootDirectory)
    {
        RootDirectory = rootDirectory;

        SettingsFilePath = Path.Combine(RootDirectory, "settings.json");
        AnnotationDirectoryPath = Path.Combine(RootDirectory, "annotations");
        ThumbnailDirectoryPath = Path.Combine(RootDirectory, "thumbnails");
    }

    public string RootDirectory { get; }

    public string SettingsFilePath { get; }

    public string AnnotationDirectoryPath { get; }

    public string ThumbnailDirectoryPath { get; }

    public void EnsureCreated()
    {
        Directory.CreateDirectory(RootDirectory);
        Directory.CreateDirectory(AnnotationDirectoryPath);
        Directory.CreateDirectory(ThumbnailDirectoryPath);
    }

    public string GetAnnotationFilePath(string rootPath)
    {
        EnsureCreated();

        var normalized = Path.GetFullPath(rootPath)
            .Trim()
            .ToUpperInvariant();

        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        var hash = Convert.ToHexString(bytes).ToLowerInvariant();

        return Path.Combine(AnnotationDirectoryPath, $"{hash}.json");
    }
}
