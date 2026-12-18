using Klipper.Core.Models;

namespace Klipper.App.ViewModels;

public sealed class FolderEntryViewModel
{
    public FolderEntryViewModel(FolderEntry folder)
    {
        Folder = folder;
    }

    public FolderEntry Folder { get; }

    public string Name => Folder.Name;

    public string FullPath => Folder.FullPath;

    public string RelativePath => Folder.RelativePath;
}
