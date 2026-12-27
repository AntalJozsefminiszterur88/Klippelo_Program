using System.Net;
using System.Runtime.InteropServices;
using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.ObsHealth;
using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;

namespace Klipper.Web.Api.Endpoints;

public static class SystemEndpoints
{
    private static readonly HttpClient VatiVisionHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3),
    };

    private static readonly string ProcessInstanceId = Guid.NewGuid().ToString("N");
    private static readonly JsonSerializerOptions CaptureEventJsonOptions = new(JsonSerializerDefaults.Web);

    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/system/health", () => Results.Ok(new { status = "ok", instanceId = ProcessInstanceId }))
            .WithName("Health")
            .WithOpenApi();

        group.MapGet("/system/info", GetSystemInfoAsync)
            .WithName("SystemInfo")
            .WithOpenApi();

        group.MapGet("/system/update/check", CheckUpdateAsync)
            .WithName("CheckUpdate")
            .WithOpenApi();

        group.MapPost("/system/update/apply", ApplyUpdateAsync)
            .WithName("ApplyUpdate")
            .WithOpenApi();

        group.MapGet("/system/ffmpeg/status", GetFfmpegStatus)
            .WithName("GetFfmpegStatus")
            .WithOpenApi();

        group.MapPost("/system/ffmpeg/install", InstallFfmpegAsync)
            .WithName("InstallFfmpeg")
            .WithOpenApi();

        group.MapPost("/system/pick-folder", PickFolderAsync)
            .WithName("PickFolder")
            .WithOpenApi();

        group.MapPost("/system/shutdown", ShutdownApp)
            .WithName("ShutdownApp")
            .WithOpenApi();

        group.MapPost("/system/obs/check", CheckObsHealthAsync)
            .WithName("CheckObsHealth")
            .WithOpenApi();

        group.MapPost("/system/obs/restart", RestartObsAsync)
            .WithName("RestartObs")
            .WithOpenApi();

        group.MapPost("/system/mic/recover", RecoverMicAsync)
            .WithName("RecoverMic")
            .WithOpenApi();

        group.MapPost("/system/vativision/share", ShareWithVatiVisionAsync)
            .WithName("ShareWithVatiVision")
            .WithOpenApi();

        group.MapGet("/events/source-root", StreamSourceRootEventsAsync)
            .WithName("SourceRootEvents")
            .ExcludeFromDescription();

        return group;
    }

    private static async Task<IResult> GetSystemInfoAsync(
        IAppSettingsStore settingsStore,
        ObsClipSorterHostedService obsSorter,
        AppUpdateService updateService,
        AutostartService autostartService,
        FfmpegInstallerService ffmpegInstaller,
        ObsHealthMonitorHostedService obsHealthMonitor,
        PipeWireMicResumeGuardHostedService micResumeGuard,
        CancellationToken cancellationToken)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        var sorter = obsSorter.GetStatus();
        var autostart = autostartService.GetStatus();
        var obsHealth = MapObsHealth(obsHealthMonitor.GetStatus());
        var micGuard = MapMicGuard(micResumeGuard.GetStatus());
        var (installMode, _) = updateService.DetectInstallMode();
        var platform = OperatingSystem.IsWindows()
            ? "windows"
            : OperatingSystem.IsLinux()
                ? "linux"
                : OperatingSystem.IsMacOS()
                    ? "macos"
                    : "other";

        var keepRunning = ClipSourceModes.HasBackgroundWork(settings.ClipSourceMode)
            && settings.KeepRunningInBackgroundWhenObs
            && obsSorter.IsActive;

        return Results.Ok(new SystemInfoDto(
            Platform: platform,
            OsDescription: RuntimeInformation.OSDescription,
            Version: updateService.GetCurrentVersion(),
            InstallMode: installMode,
            KeepRunningInBackground: keepRunning,
            ObsSorter: new ObsSorterStatusDto(
                IsEnabled: sorter.IsEnabled,
                IsRunning: sorter.IsRunning,
                WatchingPath: sorter.WatchingPath,
                OutputRootPath: sorter.OutputRootPath,
                LoadedGamesCount: sorter.LoadedGamesCount,
                LastSortedClip: sorter.LastSortedClip,
                LastSortedFolder: sorter.LastSortedFolder,
                LastSortedAtUtc: sorter.LastSortedAtUtc,
                LastError: sorter.LastError,
                ActiveWindowSummary: sorter.ActiveWindowSummary),
            AutostartEnabled: autostart.IsEnabled,
            AutostartPath: autostart.EntryPath,
            AutostartError: autostart.LastError,
            FfmpegAvailable: ffmpegInstaller.GetStatus().IsAvailable,
            ObsHealth: obsHealth,
            MicResumeGuard: micGuard));
    }

    private static async Task<IResult> CheckObsHealthAsync(
        ObsHealthMonitorHostedService obsHealthMonitor,
        CancellationToken cancellationToken)
    {
        var health = await obsHealthMonitor.CheckNowAsync(cancellationToken);
        return Results.Ok(MapObsHealth(health));
    }

    private static async Task<IResult> RestartObsAsync(
        ObsHealthMonitorHostedService obsHealthMonitor,
        CancellationToken cancellationToken)
    {
        var (ok, message, health) = await obsHealthMonitor.RestartObsAndRecheckAsync(cancellationToken);
        return Results.Ok(new ObsRestartResultDto(ok, message, MapObsHealth(health)));
    }

    private static async Task<IResult> RecoverMicAsync(
        PipeWireMicResumeGuardHostedService micResumeGuard,
        ObsHealthMonitorHostedService obsHealthMonitor,
        CancellationToken cancellationToken)
    {
        var status = await micResumeGuard.CheckAndRecoverAsync(cancellationToken);
        obsHealthMonitor.RequestImmediateCheck();
        return Results.Ok(MapMicGuard(status));
    }

    private static ObsHealthStatusDto MapObsHealth(ObsHealthSnapshot snapshot) =>
        new(
            IsEnabled: snapshot.IsEnabled,
            ObsRunning: snapshot.ObsRunning,
            ReplayBufferActive: snapshot.ReplayBufferActive,
            DesktopAudioHealthy: snapshot.DesktopAudioHealthy,
            MicAudioHealthy: snapshot.MicAudioHealthy,
            Issues: snapshot.Issues.Select(i => new ObsHealthIssueDto(i.Category, i.Summary)).ToList(),
            LastCheckedAtUtc: snapshot.LastCheckedAtUtc,
            LastSilentClipName: snapshot.LastSilentClipName,
            LastRestartAtUtc: snapshot.LastRestartAtUtc,
            LastRestartMessage: snapshot.LastRestartMessage);

    private static MicResumeGuardStatusDto MapMicGuard(MicResumeGuardStatus status) =>
        new(
            IsSupported: status.IsSupported,
            IsRunning: status.IsRunning,
            TrackedUsbMicCount: status.TrackedUsbMicCount,
            LastMessage: status.LastMessage,
            LastCheckAtUtc: status.LastCheckAtUtc,
            LastRecoveryAtUtc: status.LastRecoveryAtUtc);

    private static IResult GetFfmpegStatus(FfmpegInstallerService ffmpegInstaller) =>
        Results.Ok(ffmpegInstaller.GetStatus());

    private static async Task<IResult> InstallFfmpegAsync(
        FfmpegInstallerService ffmpegInstaller,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await ffmpegInstaller.InstallAsync(cancellationToken));
        }
        catch (Exception error)
        {
            return Results.Problem(
                title: "FFmpeg telepítési hiba",
                detail: error.Message,
                statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> CheckUpdateAsync(
        AppUpdateService updateService,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await updateService.CheckForUpdateAsync(cancellationToken));
        }
        catch (Exception error)
        {
            return Results.Problem(title: "Frissítés ellenőrzési hiba", detail: error.Message, statusCode: StatusCodes.Status502BadGateway);
        }
    }

    private static async Task<IResult> ApplyUpdateAsync(
        HttpRequest httpRequest,
        AppUpdateService updateService,
        CancellationToken cancellationToken)
    {
        try
        {
            var baseUrl = $"{httpRequest.Scheme}://{httpRequest.Host}";
            return Results.Ok(await updateService.ApplyUpdateAsync(baseUrl, cancellationToken));
        }
        catch (WorkspaceBusyException error)
        {
            return Results.Problem(title: "Művelet folyamatban", detail: error.Message, statusCode: StatusCodes.Status409Conflict);
        }
        catch (InvalidOperationException error)
        {
            return Results.Problem(title: "Frissítési hiba", detail: error.Message, statusCode: StatusCodes.Status400BadRequest);
        }
        catch (Exception error)
        {
            return Results.Problem(title: "Frissítési hiba", detail: error.Message, statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> PickFolderAsync(
        PickFolderRequest? request,
        FolderPickerService folderPicker,
        CancellationToken cancellationToken)
    {
        try
        {
            var picked = await folderPicker.PickFolderAsync(request?.InitialPath, cancellationToken);
            return Results.Ok(new PickFolderResponseDto(picked));
        }
        catch (InvalidOperationException error)
        {
            return Results.Problem(title: "Mappaválasztó hiba", detail: error.Message, statusCode: StatusCodes.Status400BadRequest);
        }
    }

    private static IResult ShutdownApp(IHostApplicationLifetime lifetime)
    {
        _ = Task.Run(async () =>
        {
            await Task.Delay(250);
            lifetime.StopApplication();
        });
        return Results.Ok(new { ok = true });
    }

    private static async Task<IResult> ShareWithVatiVisionAsync(CancellationToken cancellationToken)
    {
        try
        {
            var jsonPayload = JsonSerializer.Serialize(new
            {
                titleQuery = "Klippelő Program",
                startBroadcast = true,
            });
            using var content = new StringContent(
                jsonPayload,
                System.Text.Encoding.UTF8,
                "application/json");
            using var response = await VatiVisionHttpClient.PostAsync(
                "http://127.0.0.1:47831/api/share-window",
                content,
                cancellationToken);

            var body = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                var detail = ExtractVatiVisionMessage(body)
                    ?? $"A VatiVision Broadcaster hibát jelzett (HTTP {(int)response.StatusCode}).";
                return Results.Problem(
                    detail: detail,
                    statusCode: (int)response.StatusCode);
            }

            return Results.Content(body, "application/json");
        }
        catch (HttpRequestException)
        {
            return Results.Problem(
                detail: "A VatiVision Broadcaster nem fut. Indítsd el a VatiVision Pro alkalmazást, majd próbáld újra.",
                statusCode: (int)HttpStatusCode.ServiceUnavailable);
        }
        catch (TaskCanceledException)
        {
            return Results.Problem(
                detail: "A VatiVision Broadcaster nem válaszolt időben.",
                statusCode: (int)HttpStatusCode.GatewayTimeout);
        }
    }

    private static string? ExtractVatiVisionMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var message))
            {
                return message.GetString();
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static async Task StreamSourceRootEventsAsync(
        HttpContext httpContext,
        SourceRootChangeMonitor changeMonitor,
        ClientPresenceTracker presence,
        BuiltInCaptureHostedService capture,
        CancellationToken cancellationToken)
    {
        httpContext.Response.Headers.CacheControl = "no-cache";
        httpContext.Response.Headers.Connection = "keep-alive";
        httpContext.Response.ContentType = "text/event-stream";

        // Amíg ez a kapcsolat él, van nyitva fül. A fül bezárásakor a böngésző
        // elejti a kapcsolatot, a using pedig kivezeti a jelenlétet -- erre
        // épül az üresjárati leállás.
        using var registration = presence.Track();

        try
        {
            var lastSeenRevision = changeMonitor.CurrentRevision;
            await WriteEventAsync(httpContext, new SourceRootEventDto(
                Revision: lastSeenRevision,
                Reason: changeMonitor.LastReason,
                ChangedAtUtc: changeMonitor.LastChangedAtUtc), cancellationToken);

            // A beépített rögzítő élő állapota ugyanezen a kapcsolaton megy ("capture"
            // esemény): a böngésző gépenként csak néhány párhuzamos kapcsolatot enged,
            // egy második eseményfolyam fülenként hamar kimerítené a keretet.
            DateTimeOffset? lastCaptureUpdate = null;
            var tick = 0;

            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
                tick++;

                var captureStatus = capture.GetStatus();
                if (captureStatus.UpdatedAtUtc != lastCaptureUpdate)
                {
                    lastCaptureUpdate = captureStatus.UpdatedAtUtc;
                    var captureJson = JsonSerializer.Serialize(captureStatus, CaptureEventJsonOptions);
                    await httpContext.Response.WriteAsync("event: capture\n", cancellationToken);
                    await httpContext.Response.WriteAsync($"data: {captureJson}\n\n", cancellationToken);
                    await httpContext.Response.Body.FlushAsync(cancellationToken);
                }

                if (tick % 2 != 0)
                {
                    continue;
                }

                if (changeMonitor.CurrentRevision == lastSeenRevision)
                {
                    await httpContext.Response.WriteAsync(": keep-alive\n\n", cancellationToken);
                    await httpContext.Response.Body.FlushAsync(cancellationToken);
                    continue;
                }

                lastSeenRevision = changeMonitor.CurrentRevision;

                await WriteEventAsync(httpContext, new SourceRootEventDto(
                    Revision: lastSeenRevision,
                    Reason: changeMonitor.LastReason,
                    ChangedAtUtc: changeMonitor.LastChangedAtUtc), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // A fül bezárult vagy a szerver áll le: ez a rendes vég, nem hiba.
        }
    }

    private static async Task WriteEventAsync(
        HttpContext httpContext,
        SourceRootEventDto payload,
        CancellationToken cancellationToken)
    {
        var json = JsonSerializer.Serialize(payload);
        await httpContext.Response.WriteAsync("event: source-root\n", cancellationToken);
        await httpContext.Response.WriteAsync($"data: {json}\n\n", cancellationToken);
        await httpContext.Response.Body.FlushAsync(cancellationToken);
    }
}
