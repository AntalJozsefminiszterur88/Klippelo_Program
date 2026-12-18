using Avalonia.Controls;
using Avalonia.Interactivity;
using Klipper.App.Services;
using Klipper.App.ViewModels;
using Klipper.Core.Models;
using Microsoft.Extensions.DependencyInjection;

namespace Klipper.App.Views;

public partial class MainWindow : Window
{
    private bool initialized;
    private VideoViewerWindow? viewerWindow;
    private MainWindowViewModel? subscribedViewModel;

    public MainWindow()
    {
        InitializeComponent();
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        if (subscribedViewModel is not null)
        {
            subscribedViewModel.ExportCompleted -= HandleExportCompleted;
        }

        subscribedViewModel = DataContext as MainWindowViewModel;
        if (subscribedViewModel is not null)
        {
            subscribedViewModel.ExportCompleted += HandleExportCompleted;
        }

        base.OnDataContextChanged(e);
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (initialized || DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        initialized = true;
        await viewModel.InitializeAsync();
    }

    private async void OpenSettings_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel)
        {
            return;
        }

        var window = new SettingsWindow
        {
            DataContext = new SettingsWindowViewModel(
                viewModel.CurrentSettings,
                viewModel.ApplySettingsAsync)
        };

        await window.ShowDialog(this);
    }

    private void OpenClipViewer_Click(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel viewModel
            || sender is not Control control
            || control.Tag is not ClipItemViewModel clip)
        {
            return;
        }

        var previewController = App.Services.GetRequiredService<IVideoPreviewController>();
        var clips = viewModel.Clips.ToList();
        var initialIndex = clips.IndexOf(clip);
        viewerWindow?.Close();

        viewerWindow = new VideoViewerWindow
        {
            DataContext = new VideoViewerViewModel(
                clips,
                initialIndex,
                previewController,
                viewModel.SaveAssignedNameAsync,
                viewModel.ClearAssignedNameAsync)
        };

        viewerWindow.Closed += HandleViewerClosed;
        viewerWindow.Show(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        if (subscribedViewModel is not null)
        {
            subscribedViewModel.ExportCompleted -= HandleExportCompleted;
            subscribedViewModel = null;
        }

        if (viewerWindow is not null)
        {
            viewerWindow.Closed -= HandleViewerClosed;
            viewerWindow.Close();
            viewerWindow = null;
        }

        base.OnClosed(e);
    }

    private void HandleViewerClosed(object? sender, EventArgs e)
    {
        if (sender is VideoViewerWindow closedWindow)
        {
            closedWindow.Closed -= HandleViewerClosed;
        }

        if (ReferenceEquals(sender, viewerWindow))
        {
            viewerWindow = null;
        }
    }

    private async void HandleExportCompleted(object? sender, ClipExportResult result)
    {
        var summaryWindow = new ExportSummaryWindow
        {
            DataContext = new ExportSummaryWindowViewModel(result)
        };

        await summaryWindow.ShowDialog(this);
    }
}
