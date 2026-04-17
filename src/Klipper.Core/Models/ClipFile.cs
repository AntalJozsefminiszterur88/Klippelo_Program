namespace Klipper.Core.Models;

public sealed record ClipFile(
    string RootPath,
    string FullPath,
    string RelativePath,
    string DirectoryRelativePath,
    string FileName,
    string Extension,
    long SizeBytes,
    DateTimeOffset ModifiedAtUtc)
{
    public string DefaultDisplayName => Path.GetFileNameWithoutExtension(FileName);
}
