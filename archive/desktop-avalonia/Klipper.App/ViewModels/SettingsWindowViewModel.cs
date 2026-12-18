using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Klipper.Core.Models;

namespace Klipper.App.ViewModels;

public sealed partial class SettingsWindowViewModel : ViewModelBase
{
    private readonly Func<AppSettings, Task> saveCallback;

    public SettingsWindowViewModel(
        AppSettings initialSettings,
        Func<AppSettings, Task> saveCallback)
    {
        this.saveCallback = saveCallback;
        sourceRootPath = initialSettings.SourceRootPath;
        exportRootPath = initialSettings.ExportRootPath;
        serverUrl = initialSettings.ServerUrl;
    }

    public event EventHandler? RequestClose;

    [ObservableProperty]
    private string sourceRootPath = string.Empty;

    [ObservableProperty]
    private string exportRootPath = string.Empty;

    [ObservableProperty]
    private string serverUrl = AppSettings.Empty.ServerUrl;

    [ObservableProperty]
    private string statusMessage = "Állítsd be az OBS forrását, az export mappát és a szerver URL-t.";

    [ObservableProperty]
    private bool isBusy;

    [RelayCommand(CanExecute = nameof(CanSave))]
    private async Task SaveAsync()
    {
        try
        {
            IsBusy = true;
            SaveCommand.NotifyCanExecuteChanged();

            await saveCallback(new AppSettings(
                SourceRootPath.Trim(),
                ExportRootPath.Trim(),
                ServerUrl.Trim()));

            StatusMessage = "Beállítások elmentve.";
            RequestClose?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception exception)
        {
            StatusMessage = $"Mentési hiba: {exception.Message}";
        }
        finally
        {
            IsBusy = false;
            SaveCommand.NotifyCanExecuteChanged();
        }
    }

    private bool CanSave()
    {
        return !IsBusy && !string.IsNullOrWhiteSpace(ServerUrl);
    }

    partial void OnServerUrlChanged(string value)
    {
        SaveCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsBusyChanged(bool value)
    {
        SaveCommand.NotifyCanExecuteChanged();
    }
}
