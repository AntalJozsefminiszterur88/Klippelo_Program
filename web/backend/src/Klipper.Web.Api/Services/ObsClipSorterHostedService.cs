using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.ObsSorter;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Web.Api.Services;

public sealed class ObsClipSorterHostedService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(250);

    private readonly IAppSettingsStore settingsStore;
    private readonly IHostEnvironment environment;
    private readonly ILogger<ObsClipSorterHostedService> logger;
    private readonly AutostartService? autostartService;
    private readonly ObsClipSorterEngine engine;

    public event Action<string>? ClipSorted;

    public ObsClipSorterHostedService(
        IAppSettingsStore settingsStore,
        IActiveWindowDetector windowDetector,
        AppDataPaths appDataPaths,
        IHostEnvironment environment,
        ILogger<ObsClipSorterHostedService> logger,
        AutostartService? autostartService = null)
    {
        this.settingsStore = settingsStore;
        this.environment = environment;
        this.logger = logger;
        this.autostartService = autostartService;

        var gameIndex = GameMatcherIndex.LoadDefault(appDataPaths);
        engine = new ObsClipSorterEngine(windowDetector, gameIndex, logger);
        engine.ClipSorted += path => ClipSorted?.Invoke(path);
    }

    public bool IsActive => engine.IsEnabled;

    public ObsSorterStatusSnapshot GetStatus() => engine.GetStatus();

    public Task ReloadSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var isObs = string.Equals(
            ClipSourceModes.Normalize(settings.ClipSourceMode),
            ClipSourceModes.Obs,
            StringComparison.Ordinal);

        var incoming = settings.ObsOutputPath?.Trim() ?? string.Empty;
        var outputRoot = string.IsNullOrWhiteSpace(settings.SourceRootPath)
            ? incoming
            : settings.SourceRootPath.Trim();

        engine.Configure(
            enabled: isObs && !string.IsNullOrWhiteSpace(incoming),
            watchIncomingDir: incoming,
            destinationOutputRoot: outputRoot,
            processExistingImmediately: true);

        if (engine.IsEnabled && !environment.IsEnvironment("Testing"))
        {
            engine.Tick(DateTimeOffset.UtcNow);
        }

        autostartService?.Sync(settings);

        return Task.CompletedTask;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (environment.IsEnvironment("Testing"))
        {
            return;
        }

        try
        {
            var settings = await settingsStore.LoadAsync(stoppingToken);
            await ReloadSettingsAsync(settings, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Nem sikerült betölteni az OBS szortírozó beállításait induláskor.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (engine.IsEnabled)
                {
                    engine.Tick(DateTimeOffset.UtcNow);
                }

                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Váratlan hiba az OBS klip szortírozó ciklusban.");
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }
}
