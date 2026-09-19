using Klipper.Web.Api.Options;
using Microsoft.Extensions.Options;

namespace Klipper.Web.Api.Services;

/// <summary>
/// Leállítja a backendet, amikor az utolsó böngészőfül is bezárult.
/// </summary>
/// <remarks>
/// A Klipper Pro asztali használatra készült: a parancsikonról indul, és nincs
/// értelme tovább futnia, mint ameddig nézik. Két türelmi idő védi a téves
/// leállástól:
/// <list type="bullet">
/// <item>indulás után <see cref="WebUiOptions.StartupGraceSeconds"/> ideig
/// megvárjuk, amíg a böngésző felcsatlakozik;</item>
/// <item>a fül bezárása (vagy egy sima F5) után
/// <see cref="WebUiOptions.IdleShutdownSeconds"/> ideig még várunk, mert az
/// oldal újratöltése is rövid időre elejti a kapcsolatot.</item>
/// </list>
/// </remarks>
public sealed class IdleShutdownHostedService(
    ClientPresenceTracker presence,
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
}
