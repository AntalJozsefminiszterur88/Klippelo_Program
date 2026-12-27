using System.Text.RegularExpressions;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.ObsHealth;
using Klipper.Infrastructure.Utilities;

namespace Klipper.Web.Api.Services;

public sealed partial class ObsHealthMonitorHostedService : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SilentClipCooldown = TimeSpan.FromMinutes(5);

    private readonly IAppSettingsStore settingsStore;
    private readonly ObsClipSorterHostedService obsSorter;
    private readonly DesktopAlertService desktopAlert;
    private readonly ObsProcessRestarter obsRestarter;
    private readonly AppDataPaths appDataPaths;
    private readonly IHostEnvironment environment;
    private readonly ILogger<ObsHealthMonitorHostedService> logger;
    private readonly ObsAlertTracker alertTracker = new();
    private readonly SemaphoreSlim wakeSignal = new(0, 1);
    private readonly object gate = new();

    private ObsHealthSnapshot currentSnapshot = new(
        IsEnabled: false,
        ObsRunning: false,
        ReplayBufferActive: null,
        DesktopAudioHealthy: true,
        MicAudioHealthy: true,
        Issues: [],
        LastCheckedAtUtc: null,
        LastSilentClipName: null,
        LastRestartAtUtc: null,
        LastRestartMessage: null);

    private DateTimeOffset lastSilentAlertUtc = DateTimeOffset.MinValue;
    private CancellationToken serviceStoppingToken = CancellationToken.None;

    public ObsHealthMonitorHostedService(
        IAppSettingsStore settingsStore,
        ObsClipSorterHostedService obsSorter,
        DesktopAlertService desktopAlert,
        ObsProcessRestarter obsRestarter,
        AppDataPaths appDataPaths,
        IHostEnvironment environment,
        ILogger<ObsHealthMonitorHostedService> logger)
    {
        this.settingsStore = settingsStore;
        this.obsSorter = obsSorter;
        this.desktopAlert = desktopAlert;
        this.obsRestarter = obsRestarter;
        this.appDataPaths = appDataPaths;
        this.environment = environment;
        this.logger = logger;

        this.obsSorter.ClipSorted += OnClipSorted;
    }

    public ObsHealthSnapshot GetStatus()
    {
        lock (gate)
        {
            return currentSnapshot;
        }
    }

    public void RequestImmediateCheck()
    {
        if (wakeSignal.CurrentCount == 0)
        {
            try
            {
                wakeSignal.Release();
            }
            catch (SemaphoreFullException)
            {
            }
        }
    }

    public async Task<ObsHealthSnapshot> CheckNowAsync(CancellationToken cancellationToken = default)
    {
        var enabled = await IsObsModeEnabledAsync(cancellationToken);
        var nowUtc = DateTimeOffset.UtcNow;

        if (!enabled)
        {
            return UpdateSnapshot(prev => prev with
            {
                IsEnabled = false,
                Issues = [],
                LastCheckedAtUtc = nowUtc,
            });
        }

        var obsRunning = await obsRestarter.IsObsRunningAsync(cancellationToken);
        if (!obsRunning)
        {
            var stoppedIssues = ObsAudioHealthEvaluator.EvaluateHealth(
                obsRunning: false,
                isLinux: OperatingSystem.IsLinux(),
                obsWs: null,
                sources: new Dictionary<string, PactlSourceInfo>(),
                sourceOutputs: [],
                pwLinks: new Dictionary<string, HashSet<string>>());

            return UpdateSnapshot(prev => prev with
            {
                IsEnabled = true,
                ObsRunning = false,
                ReplayBufferActive = false,
                DesktopAudioHealthy = false,
                MicAudioHealthy = false,
                Issues = stoppedIssues,
                LastCheckedAtUtc = nowUtc,
            });
        }

        var obsConfigDir = ObsAudioHealthEvaluator.FindObsConfigDirectory();
        var recTracks = ObsAudioHealthEvaluator.ReadObsRecordingTracks(obsConfigDir);
        var obsWs = await ObsWebSocketClient.QueryAsync(obsConfigDir, cancellationToken);

        var defaultSink = string.Empty;
        var defaultSource = string.Empty;
        var sources = new Dictionary<string, PactlSourceInfo>(StringComparer.Ordinal);
        var sourceOutputs = new List<PactlSourceOutputInfo>();
        var pwLinks = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);

        if (OperatingSystem.IsLinux())
        {
            var infoTask = ObsProcessRestarter.RunShortAsync("pactl", ["info"], cancellationToken);
            var sourcesTask = ObsProcessRestarter.RunShortAsync("pactl", ["list", "sources"], cancellationToken);
            var outputsTask = ObsProcessRestarter.RunShortAsync("pactl", ["list", "source-outputs"], cancellationToken);
            var pwTask = ObsProcessRestarter.RunShortAsync("pw-link", ["-l"], cancellationToken);
            await Task.WhenAll(infoTask, sourcesTask, outputsTask, pwTask);

            var info = infoTask.Result;
            if (info.ExitCode == 0)
            {
                var sinkMatch = DefaultSinkRegex().Match(info.StdOut);
                var srcMatch = DefaultSourceRegex().Match(info.StdOut);
                defaultSink = sinkMatch.Success ? sinkMatch.Groups[1].Value : string.Empty;
                defaultSource = srcMatch.Success ? srcMatch.Groups[1].Value : string.Empty;
            }

            if (sourcesTask.Result.ExitCode == 0)
            {
                sources = ObsAudioHealthEvaluator.ParsePactlSources(sourcesTask.Result.StdOut);
            }

            if (outputsTask.Result.ExitCode == 0)
            {
                sourceOutputs = ObsAudioHealthEvaluator.ParsePactlSourceOutputs(outputsTask.Result.StdOut);
            }

            if (pwTask.Result.ExitCode == 0)
            {
                pwLinks = ObsAudioHealthEvaluator.ParsePwLinks(pwTask.Result.StdOut);
            }
        }

        var issues = ObsAudioHealthEvaluator.EvaluateHealth(
            obsRunning: true,
            isLinux: OperatingSystem.IsLinux(),
            obsWs: obsWs,
            sources: sources,
            sourceOutputs: sourceOutputs,
            pwLinks: pwLinks,
            defaultSink: defaultSink,
            defaultSource: defaultSource,
            recTracks: recTracks);

        return UpdateSnapshot(prev => prev with
        {
            IsEnabled = true,
            ObsRunning = true,
            ReplayBufferActive = obsWs?.ReplayActive,
            DesktopAudioHealthy = !issues.Any(i => i.Category == "desktop_audio"),
            MicAudioHealthy = !issues.Any(i => i.Category == "mic_audio"),
            Issues = issues,
            LastCheckedAtUtc = nowUtc,
        });
    }

    public async Task<(bool Success, string Message, ObsHealthSnapshot Health)> RestartObsAndRecheckAsync(
        CancellationToken cancellationToken = default)
    {
        var nowUtc = DateTimeOffset.UtcNow;
        alertTracker.RecordRestartAttempted(nowUtc);

        var (ok, message) = await obsRestarter.RestartObsAsync(cancellationToken);
        ObsHealthSnapshot health = GetStatus();

        if (ok)
        {
            for (var attempt = 0; attempt < 8; attempt++)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                health = await CheckNowAsync(cancellationToken);
                if (health.ObsRunning && health.Issues.Count == 0)
                {
                    break;
                }
            }

            var finalMsg = health.Issues.Count == 0
                ? "Az OBS újraindult, mindkét hangforrás és a Replay Buffer rendben."
                : $"{message} Ellenőrzés után még fennálló gond: {string.Join("; ", health.Issues.Select(i => i.Summary))}";

            UpdateSnapshot(prev => prev with
            {
                LastRestartAtUtc = DateTimeOffset.UtcNow,
                LastRestartMessage = finalMsg,
            });

            await desktopAlert.SendNotificationAsync(
                health.Issues.Count == 0 ? "OBS újraindítva — hangrendszer OK" : "OBS újraindítva — továbbra is hiba",
                finalMsg,
                critical: health.Issues.Count > 0,
                cancellationToken);

            return (ok, finalMsg, GetStatus());
        }

        UpdateSnapshot(prev => prev with
        {
            LastRestartAtUtc = DateTimeOffset.UtcNow,
            LastRestartMessage = message,
        });

        await desktopAlert.SendNotificationAsync(
            "OBS újraindítása sikertelen",
            message,
            critical: true,
            cancellationToken);

        return (false, message, health);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (environment.IsEnvironment("Testing"))
        {
            return;
        }

        serviceStoppingToken = stoppingToken;
        logger.LogInformation("OBS hang- és Replay Buffer figyelő elindult.");

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var snapshot = await CheckNowAsync(stoppingToken);
                if (snapshot.IsEnabled)
                {
                    var decision = alertTracker.Process(snapshot.Issues, DateTimeOffset.UtcNow);
                    if (decision.ShouldNotify)
                    {
                        logger.LogWarning("OBS figyelmeztetés [{Urgency}]: {Title}", decision.Urgency, decision.Title);
                        await desktopAlert.SendNotificationAsync(
                            decision.Title,
                            decision.Body,
                            critical: string.Equals(decision.Urgency, "critical", StringComparison.OrdinalIgnoreCase),
                            stoppingToken);
                    }

                    if (decision.ShouldPromptRestart)
                    {
                        var dialogText = $"{decision.Body}\n\nSzeretnéd most újraindítani az OBS-t a hiba javításához?";
                        _ = Task.Run(
                            () => PromptAndMaybeRestartAsync(decision.Title, dialogText, stoppingToken),
                            stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "Váratlan hiba az OBS hangfigyelő ciklusban.");
            }

            try
            {
                await wakeSignal.WaitAsync(PollInterval, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private async Task PromptAndMaybeRestartAsync(string title, string dialogText, CancellationToken cancellationToken)
    {
        try
        {
            var confirmed = await desktopAlert.AskRestartObsConfirmationAsync(title, dialogText, cancellationToken);
            if (confirmed)
            {
                await RestartObsAndRecheckAsync(cancellationToken);
            }
            else
            {
                alertTracker.RecordRestartDismissed(DateTimeOffset.UtcNow);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Hiba az OBS újraindítási ablak kezelése közben.");
        }
    }

    private void OnClipSorted(string clipPath)
    {
        if (environment.IsEnvironment("Testing") || string.IsNullOrWhiteSpace(clipPath))
        {
            return;
        }

        _ = Task.Run(() => CheckSortedClipVolumeAsync(clipPath, serviceStoppingToken));
    }

    private async Task CheckSortedClipVolumeAsync(string clipPath, CancellationToken cancellationToken)
    {
        try
        {
            if (!File.Exists(clipPath))
            {
                return;
            }

            // Beépített rögzítő módban is a szortírozó jelez, de ott nincs OBS, amit
            // újra lehetne indítani: a némaságot a rögzítő élő állapota mutatja.
            if (!await IsObsModeEnabledAsync(cancellationToken))
            {
                return;
            }

            var ffmpeg = MediaBinaryResolver.Resolve("ffmpeg", appDataPaths);
            if (string.IsNullOrWhiteSpace(ffmpeg))
            {
                return;
            }

            var result = await ObsProcessRestarter.RunShortAsync(
                ffmpeg,
                ["-nostdin", "-hide_banner", "-i", clipPath, "-map", "0:a:0", "-af", "volumedetect", "-f", "null", "-"],
                cancellationToken,
                timeoutMs: 30000);

            var (isSilent, maxDb) = ObsAudioHealthEvaluator.ParseVolumedetect(result.StdErr);
            if (isSilent != true)
            {
                return;
            }

            var fileName = Path.GetFileName(clipPath);
            var detail = maxDb is null ? "nincs hangsáv" : $"max hangerő: {maxDb.Value:F1} dB";
            var nowUtc = DateTimeOffset.UtcNow;

            UpdateSnapshot(prev => prev with { LastSilentClipName = fileName });

            var shouldAlert = false;
            lock (gate)
            {
                if (nowUtc - lastSilentAlertUtc >= SilentClipCooldown)
                {
                    lastSilentAlertUtc = nowUtc;
                    shouldAlert = true;
                }
            }

            if (!shouldAlert)
            {
                return;
            }

            logger.LogWarning("Néma OBS klipp készült: {Clip} ({Detail})", fileName, detail);

            var message = $"A mentett klipp hangsávja teljesen néma: {fileName} ({detail}).\nEllenőrizd az OBS hangmérőit és a hangforrásokat.";
            await desktopAlert.SendNotificationAsync(
                "FIGYELEM: néma OBS klipp készült",
                message,
                critical: true,
                cancellationToken);

            if (alertTracker.CanPromptDialog(nowUtc))
            {
                var dialogText = $"A legutóbbi klipp ({fileName}) teljesen néma lett ({detail}).\n\nSzeretnéd újraindítani az OBS-t a hiba javításához?";
                await PromptAndMaybeRestartAsync("FIGYELEM: néma OBS klipp készült", dialogText, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Nem sikerült ellenőrizni a klipp hangerejét: {Clip}", clipPath);
        }
    }

    private async Task<bool> IsObsModeEnabledAsync(CancellationToken cancellationToken)
    {
        try
        {
            var settings = await settingsStore.LoadAsync(cancellationToken);
            return string.Equals(ClipSourceModes.Normalize(settings.ClipSourceMode), ClipSourceModes.Obs, StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private ObsHealthSnapshot UpdateSnapshot(Func<ObsHealthSnapshot, ObsHealthSnapshot> updater)
    {
        lock (gate)
        {
            currentSnapshot = updater(currentSnapshot);
            return currentSnapshot;
        }
    }

    [GeneratedRegex(@"^Default Sink:\s*(\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DefaultSinkRegex();

    [GeneratedRegex(@"^Default Source:\s*(\S+)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex DefaultSourceRegex();
}
