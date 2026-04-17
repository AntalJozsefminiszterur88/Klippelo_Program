using Avalonia.Controls;
using Avalonia.Interactivity;

namespace Klipper.App.Views;

public partial class ExportSummaryWindow : Window
{
    public ExportSummaryWindow()
    {
        InitializeComponent();
    }

    private void CloseWindow_Click(object? sender, RoutedEventArgs e)
    {
        Close();
    }
}
