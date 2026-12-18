using Avalonia.Media;
using Avalonia.Media.Imaging;
using Klipper.Core.Models;

namespace Klipper.App.ViewModels;

public sealed partial class ClipItemViewModel : ViewModelBase
{
    private static readonly IBrush ReadyBrush = Brush.Parse("#FF5FD38D");
    private static readonly IBrush IdleBrush = Brush.Parse("#FF3C5368");

    public ClipItemViewModel(ClipFile clip, string? assignedName)
    {
        Clip = clip;
        this.assignedName = assignedName;
    }

    public ClipFile Clip { get; }

    public string FileName => Clip.FileName;

    public string RelativePath => Clip.RelativePath;

    public string DefaultDisplayName => Clip.DefaultDisplayName;

    public string ModifiedLabel => Clip.ModifiedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm");

    public string SizeLabel => FormatSize(Clip.SizeBytes);

    public string DirectoryLabel => string.IsNullOrWhiteSpace(Clip.DirectoryRelativePath)
        ? "OBS root"
        : Clip.DirectoryRelativePath;

    public string SortLabel => Clip.ModifiedAtUtc.ToLocalTime().ToString("yyyy.MM.dd HH:mm");

    public string TileToolTip => $"{DisplayName}\n{SortLabel}\n{DirectoryLabel}";

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private string? assignedName;

    [CommunityToolkit.Mvvm.ComponentModel.ObservableProperty]
    private Bitmap? thumbnail;

    public string DisplayName => string.IsNullOrWhiteSpace(AssignedName)
        ? DefaultDisplayName
        : AssignedName!;

    public bool HasAssignedName => !string.IsNullOrWhiteSpace(AssignedName);

    public bool HasThumbnail => Thumbnail is not null;

    public IBrush StatusBrush => HasAssignedName ? ReadyBrush : IdleBrush;

    partial void OnAssignedNameChanged(string? value)
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(HasAssignedName));
        OnPropertyChanged(nameof(StatusBrush));
        OnPropertyChanged(nameof(TileToolTip));
    }

    partial void OnThumbnailChanged(Bitmap? value)
    {
        OnPropertyChanged(nameof(HasThumbnail));
    }

    private static string FormatSize(long sizeBytes)
    {
        var units = new[] { "B", "KB", "MB", "GB" };
        var value = sizeBytes;
        var index = 0;
        double displayValue = value;

        while (displayValue >= 1024 && index < units.Length - 1)
        {
            displayValue /= 1024;
            index++;
        }

        return $"{displayValue:0.##} {units[index]}";
    }
}
