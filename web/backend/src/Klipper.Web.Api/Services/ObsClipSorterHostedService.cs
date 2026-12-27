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

        var mode = ClipSourceModes.Normalize(settings.ClipSourceMode);
        var isObs = string.Equals(mode, ClipSourceModes.Obs, StringComparison.Ordinal);
        var isBuiltIn = string.Equals(mode, ClipSourceModes.BuiltIn, StringComparison.Ordinal);

        string incoming;
        string outputRoot;
        if (isBuiltIn)
        {
            // A beépített rögzítő a klipgyökér rejtett bejövő mappájába ment; onnan
            // ugyanaz a szortírozó viszi a klipet a játék mappájába, mint OBS módban.
            incoming = settings.GetBuiltInIncomingPath();
            outputRoot = settings.SourceRootPath?.Trim() ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(incoming) && !environment.IsEnvironment("Testing"))
            {
                try
                {
                    Directory.CreateDirectory(incoming);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning(error, "Nem sikerült létrehozni a beépített rögzítő bejövő mappáját: {Path}", incoming);
                }
            }
        }
        else
        {
            incoming = settings.ObsOutputPath?.Trim() ?? string.Empty;
            outputRoot = string.IsNullOrWhiteSpace(settings.SourceRootPath)
                ? incoming
                : settings.SourceRootPath.Trim();
        }

        engine.Configure(
            enabled: (isObs || isBuiltIn) && !string.IsNullOrWhiteSpace(incoming),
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
