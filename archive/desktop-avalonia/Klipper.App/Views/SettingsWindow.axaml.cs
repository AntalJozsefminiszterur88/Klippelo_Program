using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Klipper.App.ViewModels;

namespace Klipper.App.Views;

public partial class SettingsWindow : Window
{
    public SettingsWindow()
    {
        InitializeComponent();
    }

    protected override void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (DataContext is SettingsWindowViewModel viewModel)
        {
            viewModel.RequestClose += HandleRequestClose;
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        if (DataContext is SettingsWindowViewModel viewModel)
        {
            viewModel.RequestClose -= HandleRequestClose;
        }

        base.OnClosed(e);
    }

    private async void BrowseSourceFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsWindowViewModel viewModel)
        {
            return;
        }

        var selectedPath = await PickFolderAsync("Valaszd ki az OBS klipmappat");
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            viewModel.SourceRootPath = selectedPath;
        }
    }

    private async void BrowseExportFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsWindowViewModel viewModel)
        {
            return;
        }

        var selectedPath = await PickFolderAsync("Valaszd ki az export mappat");
        if (!string.IsNullOrWhiteSpace(selectedPath))
        {
            viewModel.ExportRootPath = selectedPath;
        }
    }

    private async Task<string?> PickFolderAsync(string title)
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.Count > 0
            ? folders[0].TryGetLocalPath()
            : null;
    }

    private void HandleRequestClose(object? sender, EventArgs e)
    {
        Close();
    }
}
