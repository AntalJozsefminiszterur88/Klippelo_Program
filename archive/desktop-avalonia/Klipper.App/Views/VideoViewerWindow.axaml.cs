using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Threading;
using Klipper.App.ViewModels;

namespace Klipper.App.Views;

public partial class VideoViewerWindow : Window
{
    private bool initialized;
    private bool closingFromDeactivation;
    private bool seekPointerCaptured;

    public VideoViewerWindow()
    {
        InitializeComponent();
        Deactivated += HandleWindowDeactivated;

        SeekSlider.AddHandler(InputElement.PointerPressedEvent, SeekSlider_PointerPressed, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        SeekSlider.AddHandler(InputElement.PointerMovedEvent, SeekSlider_PointerMoved, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
        SeekSlider.AddHandler(InputElement.PointerReleasedEvent, SeekSlider_PointerReleased, RoutingStrategies.Tunnel | RoutingStrategies.Bubble, true);
    }

    protected override async void OnOpened(EventArgs e)
    {
        base.OnOpened(e);

        if (initialized || DataContext is not VideoViewerViewModel viewModel)
        {
            return;
        }

        initialized = true;
        await viewModel.InitializeAsync();
        Dispatcher.UIThread.Post(() => VideoHost.Focus(), DispatcherPriority.Background);
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        Deactivated -= HandleWindowDeactivated;

        if (DataContext is IDisposable disposable)
        {
            disposable.Dispose();
            DataContext = null;
        }

        base.OnClosing(e);
    }

    private void CloseWindow_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override async void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);

        if (DataContext is not VideoViewerViewModel viewModel)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox)
        {
            return;
        }

        if (e.Key == Key.Left)
        {
            e.Handled = true;
            await viewModel.ShowPreviousFromUiAsync();
        }
        else if (e.Key == Key.Right)
        {
            e.Handled = true;
            await viewModel.ShowNextFromUiAsync();
        }
    }

    private void SeekSlider_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Slider slider || DataContext is not VideoViewerViewModel viewModel)
        {
            return;
        }

        seekPointerCaptured = true;
        e.Pointer.Capture(slider);
        viewModel.BeginSeek();
        UpdateSeekFromPointer(slider, viewModel, e);
        e.Handled = true;
    }

    private void SeekSlider_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!seekPointerCaptured || sender is not Slider slider || DataContext is not VideoViewerViewModel viewModel)
        {
            return;
        }

        UpdateSeekFromPointer(slider, viewModel, e);
        e.Handled = true;
    }

    private async void SeekSlider_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is not Slider slider || DataContext is not VideoViewerViewModel viewModel)
        {
            return;
        }

        if (seekPointerCaptured)
        {
            UpdateSeekFromPointer(slider, viewModel, e);
        }

        seekPointerCaptured = false;
        e.Pointer.Capture(null);
        await viewModel.CommitSeekAsync(slider.Value);
        Dispatcher.UIThread.Post(() => VideoHost.Focus(), DispatcherPriority.Background);
        e.Handled = true;
    }

    private void HandleWindowDeactivated(object? sender, EventArgs e)
    {
        if (!initialized || closingFromDeactivation || !IsVisible)
        {
            return;
        }

        closingFromDeactivation = true;
        Close();
    }

    private static void UpdateSeekFromPointer(Slider slider, VideoViewerViewModel viewModel, PointerEventArgs e)
    {
        if (slider.Bounds.Width <= 0)
        {
            return;
        }

        var pointerPosition = e.GetPosition(slider);
        var ratio = Math.Clamp(pointerPosition.X / slider.Bounds.Width, 0, 1);
        var value = slider.Minimum + ((slider.Maximum - slider.Minimum) * ratio);

        slider.Value = value;
        viewModel.UpdateSeekPreview(value);
    }
}
