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

        if (!File.Exists(appDataPaths.SettingsFilePath))
        {
            return AppSettings.Empty;
        }

        await using var stream = File.OpenRead(appDataPaths.SettingsFilePath);
        return await JsonSerializer.DeserializeAsync<AppSettings>(stream, JsonOptions, cancellationToken)
            ?? AppSettings.Empty;
    }

    public async Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        appDataPaths.EnsureCreated();

        await using var stream = File.Create(appDataPaths.SettingsFilePath);
        await JsonSerializer.SerializeAsync(stream, settings, JsonOptions, cancellationToken);
    }
}
