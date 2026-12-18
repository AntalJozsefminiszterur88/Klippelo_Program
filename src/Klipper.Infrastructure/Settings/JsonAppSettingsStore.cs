using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Infrastructure.Settings;

public sealed class JsonAppSettingsStore(AppDataPaths appDataPaths) : IAppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    public async Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default)
    {
        appDataPaths.EnsureCreated();
        var loaded = await JsonFileStore.ReadAsync<AppSettings>(
            appDataPaths.SettingsFilePath,
            JsonOptions,
            cancellationToken);
        return (loaded ?? AppSettings.Empty).Normalized();
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        appDataPaths.EnsureCreated();
        await JsonFileStore.WriteAsync(
            appDataPaths.SettingsFilePath,
            settings.Normalized(),
            JsonOptions,
            cancellationToken);
    }
}
