using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Web.Api.Options;
using Microsoft.Extensions.Options;

namespace Klipper.Web.Api.Services;

/// <summary>
/// Leállítja a backendet, amikor az utolsó böngészőfül is bezárult,
/// kivéve ha OBS vagy beépített rögzítő módban a háttérben futás engedélyezve van.
/// </summary>
public sealed class IdleShutdownHostedService(
    ClientPresenceTracker presence,
    IAppSettingsStore settingsStore,
    ObsClipSorterHostedService obsSorter,
    IOptions<WebUiOptions> options,
    IHostApplicationLifetime lifetime,
    IHostEnvironment environment,
    ILogger<IdleShutdownHostedService> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var settings = options.Value;
        if (!settings.ShutdownWhenIdle)
        {
            return;
        }

        // Teszt alatt nincs böngésző, ami csatlakozzon -- a leállítás elvinné a
        // tesztgazdát a lábunk alól.
        if (environment.IsEnvironment("Testing"))
        {
            return;
        }

        var idleTimeout = TimeSpan.FromSeconds(Math.Max(1, settings.IdleShutdownSeconds));
        var startupGrace = TimeSpan.FromSeconds(Math.Max(1, settings.StartupGraceSeconds));
        var startedAtUtc = DateTimeOffset.UtcNow;

        logger.LogInformation(
            "A backend leáll, ha {IdleTimeout} másodpercig egyetlen fül sincs nyitva.",
            idleTimeout.TotalSeconds);

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            // Egy hosszú export/feltöltés akkor is fusson végig, ha a böngésző
            // SSE-kapcsolata megszakad vagy a felhasználó közben bezárja a fület.
            if (presence.ActiveClients > 0 || presence.ActiveOperations > 0)
            {
                continue;
            }

            if (await ShouldStayAliveForObsAsync(stoppingToken))
            {
                continue;
            }

            var nowUtc = DateTimeOffset.UtcNow;

            if (!presence.EverConnected)
            {
                // Meg sem nyílt a böngésző. Ha a türelmi idő is letelt, ne
                // maradjon a gépen egy sosem használt háttérfolyamat.
                if (nowUtc - startedAtUtc < startupGrace)
                {
                    continue;
                }

                logger.LogInformation(
                    "Egyetlen fül sem csatlakozott {Grace} másodperc alatt, leállok.",
                    startupGrace.TotalSeconds);
                lifetime.StopApplication();
                return;
            }

            if (nowUtc - presence.LastChangeUtc < idleTimeout)
            {
                continue;
            }

            logger.LogInformation("Az utolsó fül is bezárult, leállok.");
            lifetime.StopApplication();
            return;
        }
    }

    private async Task<bool> ShouldStayAliveForObsAsync(CancellationToken cancellationToken)
    {
        if (!obsSorter.IsActive)
        {
            return false;
        }

        try
        {
            var settings = await settingsStore.LoadAsync(cancellationToken);
            // OBS módban a szortírozás, beépített módban maga a rögzítés is a
            // háttérben fut: egyik sem állhat le attól, hogy bezárult a böngészőfül.
            return ClipSourceModes.HasBackgroundWork(settings.ClipSourceMode)
                && settings.KeepRunningInBackgroundWhenObs;
        }
        catch
        {
            return false;
        }
    }
}
