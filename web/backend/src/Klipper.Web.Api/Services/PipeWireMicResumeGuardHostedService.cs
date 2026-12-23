using System.Collections.Concurrent;
using System.Diagnostics;
using Klipper.Infrastructure.ObsHealth;

namespace Klipper.Web.Api.Services;

public sealed class PipeWireMicResumeGuardHostedService(
    DesktopAlertService desktopAlert,
    ObsHealthMonitorHostedService obsHealthMonitor,
    IHostEnvironment environment,
    ILogger<PipeWireMicResumeGuardHostedService> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, string> rememberedProfiles = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim checkGate = new(1, 1);
    private readonly object gate = new();

    private MicResumeGuardStatus currentStatus = new(
        IsSupported: OperatingSystem.IsLinux(),
        IsRunning: false,
        TrackedUsbMicCount: 0,
        LastMessage: OperatingSystem.IsLinux() ? null : "Csak Linux/PipeWire rendszeren aktív.",
        LastCheckAtUtc: null,
        LastRecoveryAtUtc: null);

    public MicResumeGuardStatus GetStatus()
    {
        lock (gate)
        {
            return currentStatus;
        }
    }

    public async Task<MicResumeGuardStatus> CheckAndRecoverAsync(CancellationToken cancellationToken = default)
    {
        if (!OperatingSystem.IsLinux())
        {
            return GetStatus();
        }

        await checkGate.WaitAsync(cancellationToken);
        try
        {
            var nowUtc = DateTimeOffset.UtcNow;
            var cardsRes = await ObsProcessRestarter.RunShortAsync("pactl", ["list", "cards"], cancellationToken);
            var pwOutRes = await ObsProcessRestarter.RunShortAsync("pw-link", ["-o"], cancellationToken);

            if (cardsRes.ExitCode != 0 || pwOutRes.ExitCode != 0)
            {
                return UpdateStatus(prev => prev with
                {
                    LastCheckAtUtc = nowUtc,
                    LastMessage = "A PipeWire/pactl nem válaszolt.",
                });
            }

            var cards = ObsAudioHealthEvaluator.ParsePactlCards(cardsRes.StdOut);
            var trackedCount = 0;
            foreach (var card in cards)
            {
                if (!card.Name.StartsWith("alsa_card.usb-", StringComparison.Ordinal))
                {
                    continue;
                }

                if (card.ActiveProfile.Contains("input:", StringComparison.OrdinalIgnoreCase))
                {
                    rememberedProfiles[card.Name] = card.ActiveProfile;
                }

                if (rememberedProfiles.ContainsKey(card.Name))
                {
                    trackedCount++;
                }
            }

            var needingRecovery = ObsAudioHealthEvaluator.FindUsbMicCardsNeedingRecovery(
                cards,
                pwOutRes.StdOut,
                rememberedProfiles);

            if (needingRecovery.Count == 0)
            {
                return UpdateStatus(prev => prev with
                {
                    TrackedUsbMicCount = trackedCount,
                    LastCheckAtUtc = nowUtc,
                    LastMessage = trackedCount > 0
                        ? $"OK ({trackedCount} USB mikrofon aktív)."
                        : "Nem található aktív USB mikrofon.",
                });
            }

            var recoveredAny = false;
            var failedCards = new List<string>();

            foreach (var (cardName, targetProfile) in needingRecovery)
            {
                logger.LogWarning("USB mikrofon port hiányzik ({Card}) — profil újraindítása ({Profile}).", cardName, targetProfile);
                var ok = await CycleCardProfileWithVerifyAsync(cardName, targetProfile, cancellationToken);
                if (!ok)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                    ok = await CycleCardProfileWithVerifyAsync(cardName, targetProfile, cancellationToken);
                }

                if (ok)
                {
                    recoveredAny = true;
                    logger.LogInformation("USB mikrofon helyreállítva: {Card}", cardName);
                    await desktopAlert.SendNotificationAsync(
                        "Mikrofon helyreállítva alvás után",
                        $"Az USB mikrofon PipeWire kapcsolata helyreállt ({cardName}).",
                        critical: false,
                        cancellationToken);
                }
                else
                {
                    failedCards.Add(cardName);
                    logger.LogError("USB mikrofon helyreállítása sikertelen: {Card}", cardName);
                    await desktopAlert.SendNotificationAsync(
                        "FIGYELEM: az USB mikrofon nem állt helyre alvás után",
                        $"A PipeWire port nem jelent meg ({cardName}). Húzd ki és dugd vissza a mikrofont.",
                        critical: true,
                        cancellationToken);
                }
            }

            var message = failedCards.Count > 0
                ? $"Helyreállítás sikertelen: {string.Join(", ", failedCards)}"
                : recoveredAny
                    ? "Az USB mikrofon sikeresen helyreállt."
                    : "Rendben.";

            return UpdateStatus(prev => prev with
            {
                TrackedUsbMicCount = trackedCount,
                LastCheckAtUtc = DateTimeOffset.UtcNow,
                LastRecoveryAtUtc = recoveredAny ? DateTimeOffset.UtcNow : prev.LastRecoveryAtUtc,
                LastMessage = message,
            });
        }
        finally
        {
            checkGate.Release();
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!OperatingSystem.IsLinux() || environment.IsEnvironment("Testing"))
        {
            return;
        }

        UpdateStatus(prev => prev with { IsRunning = true });

        try
        {
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
            await CheckAndRecoverAsync(stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception error)
        {
            logger.LogWarning(error, "Kezdeti USB mikrofon ellenőrzés sikertelen.");
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            Process? monitor = null;
            try
            {
                var startInfo = new ProcessStartInfo("stdbuf")
                {
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                };
                startInfo.Environment["LC_ALL"] = "C";
                startInfo.ArgumentList.Add("-oL");
                startInfo.ArgumentList.Add("gdbus");
                startInfo.ArgumentList.Add("monitor");
                startInfo.ArgumentList.Add("--system");
                startInfo.ArgumentList.Add("--dest");
                startInfo.ArgumentList.Add("org.freedesktop.login1");
                startInfo.ArgumentList.Add("--object-path");
                startInfo.ArgumentList.Add("/org/freedesktop/login1");

                monitor = Process.Start(startInfo);
                if (monitor is null)
                {
                    logger.LogWarning("A gdbus monitor nem indítható; alvás-visszatérés figyelés leáll.");
                    break;
                }

                logger.LogInformation("Alvás utáni USB mikrofon-védelem figyeli a rendszerébredéseket.");

                while (!stoppingToken.IsCancellationRequested)
                {
                    var line = await monitor.StandardOutput.ReadLineAsync(stoppingToken);
                    if (line is null)
                    {
                        break;
                    }

                    if (line.Contains("PrepareForSleep", StringComparison.OrdinalIgnoreCase)
                        && line.Contains("false", StringComparison.OrdinalIgnoreCase))
                    {
                        logger.LogInformation("Rendszerébredés észlelve — USB mikrofon ellenőrzés 3 mp múlva.");
                        await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken);
                        await CheckAndRecoverAsync(stoppingToken);
                        obsHealthMonitor.RequestImmediateCheck();
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or FileNotFoundException)
            {
                logger.LogWarning("stdbuf/gdbus nem található; az alvás utáni mikrofon-figyelés nem indul el.");
                break;
            }
            catch (Exception error)
            {
                logger.LogWarning(error, "A gdbus monitor váratlanul leállt, újrapróbálás 5 mp múlva.");
            }
            finally
            {
                if (monitor is not null)
                {
                    try
                    {
                        if (!monitor.HasExited)
                        {
                            monitor.Kill(entireProcessTree: true);
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        monitor.Dispose();
                    }
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        UpdateStatus(prev => prev with { IsRunning = false });
    }

    private static async Task<bool> CycleCardProfileWithVerifyAsync(
        string cardName,
        string targetProfile,
        CancellationToken cancellationToken)
    {
        await ObsProcessRestarter.RunShortAsync("pactl", ["set-card-profile", cardName, "off"], cancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
        await ObsProcessRestarter.RunShortAsync("pactl", ["set-card-profile", cardName, targetProfile], cancellationToken);
        await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);

        var pwOut = await ObsProcessRestarter.RunShortAsync("pw-link", ["-o"], cancellationToken);
        if (pwOut.ExitCode != 0)
        {
            return false;
        }

        var nodePrefix = "alsa_input." + cardName["alsa_card.".Length..] + ".";
        return pwOut.StdOut.Contains(nodePrefix, StringComparison.Ordinal);
    }

    private MicResumeGuardStatus UpdateStatus(Func<MicResumeGuardStatus, MicResumeGuardStatus> updater)
    {
        lock (gate)
        {
            currentStatus = updater(currentStatus);
            return currentStatus;
        }
    }
}
