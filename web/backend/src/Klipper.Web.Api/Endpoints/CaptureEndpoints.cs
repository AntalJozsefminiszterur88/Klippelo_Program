using System.Text.Json;
using Klipper.Core.Abstractions;
using Klipper.Infrastructure.Capture;
using Klipper.Web.Api.Services;

namespace Klipper.Web.Api.Endpoints;

public sealed record CaptureSaveRequest(string? Kind = null, int? Seconds = null);

public sealed record CaptureActionResultDto(bool Ok, string Message, CaptureStatusSnapshot Status);

/// <summary>A beépített rögzítő HTTP felülete: állapot, eszközlista, indítás/leállítás, mentés.</summary>
public static class CaptureEndpoints
{
    public static RouteGroupBuilder MapCaptureEndpoints(this RouteGroupBuilder group)
    {
        var capture = group.MapGroup("/capture").AddEndpointFilter(RejectForeignOrigins);

        capture.MapGet("/status", (BuiltInCaptureHostedService service) => Results.Ok(service.GetStatus()))
            .WithName("CaptureStatus")
            .WithOpenApi();

        capture.MapGet("/devices", ListDevicesAsync)
            .WithName("CaptureDevices")
            .WithOpenApi();

        capture.MapPost("/start", (BuiltInCaptureHostedService service, CancellationToken ct) =>
                RunAsync(service, () => service.StartCaptureAsync(ct), "A rögzítés elindult."))
            .WithName("CaptureStart")
            .WithOpenApi();

        capture.MapPost("/stop", (BuiltInCaptureHostedService service, CancellationToken ct) =>
                RunAsync(service, () => service.StopCaptureAsync(ct), "A rögzítés leállt."))
            .WithName("CaptureStop")
            .WithOpenApi();

        capture.MapPost("/restart", (BuiltInCaptureHostedService service, CancellationToken ct) =>
                RunAsync(service, () => service.RestartCaptureAsync(ct), "A rögzítés újraindult."))
            .WithName("CaptureRestart")
            .WithOpenApi();

        // Törzs nélkül is hívható (pl. asztali gyorsbillentyűből Wayland alatt):
        //   curl -X POST http://127.0.0.1:5188/api/capture/save?kind=short
        capture.MapPost("/save", SaveReplayAsync)
            .WithName("CaptureSave")
            .WithOpenApi();

        capture.MapPost("/recording/start", (BuiltInCaptureHostedService service, CancellationToken ct) =>
                RunAsync(service, () => service.StartRecordingAsync(ct), "A felvétel elindult."))
            .WithName("CaptureRecordingStart")
            .WithOpenApi();

        capture.MapPost("/recording/stop", (BuiltInCaptureHostedService service, CancellationToken ct) =>
                RunAsync(service, () => service.StopRecordingAsync(ct), "A felvétel elkészült."))
            .WithName("CaptureRecordingStop")
            .WithOpenApi();

        capture.MapPost("/grant-permission", GrantPermissionAsync)
            .WithName("CaptureGrantPermission")
            .WithOpenApi();

        // Az élő állapot a meglévő /api/events/source-root eseményfolyamon megy
        // ("capture" esemény), hogy fülenként egyetlen kapcsolat maradjon.
        return group;
    }

    /// <summary>
    /// A rögzítőt csak a saját felületünk (vagy egy helyi parancs, Origin fejléc
    /// nélkül) vezérelheti -- egy idegen weboldal ne tudjon klipet menteni vagy
    /// leállítani a felvételt a háttérben.
    /// </summary>
    private static async ValueTask<object?> RejectForeignOrigins(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next)
    {
        var origin = context.HttpContext.Request.Headers.Origin.ToString();
        if (!string.IsNullOrWhiteSpace(origin) && !IsLocalOrigin(origin))
        {
            return Results.Problem(
                title: "Tiltott kérés",
                detail: "A beépített rögzítő csak a helyi felületről vezérelhető.",
                statusCode: StatusCodes.Status403Forbidden);
        }

        return await next(context);
    }

    public static bool IsLocalOrigin(string origin)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
        {
            return false;
        }

        return uri.IsLoopback
            || string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase);
    }

    private static async Task<IResult> ListDevicesAsync(
        BuiltInCaptureHostedService service,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await service.ListDevicesAsync(cancellationToken));
        }
        catch (CaptureEngineException error)
        {
            return Results.Problem(title: "Beépített rögzítő", detail: error.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static async Task<IResult> SaveReplayAsync(
        HttpRequest httpRequest,
        BuiltInCaptureHostedService service,
        IAppSettingsStore settingsStore,
        CancellationToken cancellationToken)
    {
        CaptureSaveRequest? request = null;
        if (httpRequest.HasJsonContentType())
        {
            try
            {
                request = await httpRequest.ReadFromJsonAsync<CaptureSaveRequest>(cancellationToken);
            }
            catch (JsonException)
            {
                return Results.Problem(title: "Hibás kérés", detail: "A kérés törzse nem érvényes JSON.", statusCode: StatusCodes.Status400BadRequest);
            }
        }

        var kind = request?.Kind ?? httpRequest.Query["kind"].ToString();
        var settings = await settingsStore.LoadAsync(cancellationToken);
        var capture = settings.BuiltInCapture;
        var isShort = string.Equals(kind, "short", StringComparison.OrdinalIgnoreCase);

        var seconds = request?.Seconds
            ?? (int.TryParse(httpRequest.Query["seconds"].ToString(), out var fromQuery) ? fromQuery : (int?)null)
            ?? (isShort ? capture.ShortClipSeconds : capture.LongClipSeconds);
        seconds = Math.Clamp(seconds, 1, 600);

        // A fájlnév-szokás: a hosszú klip az eredeti nevet viseli, minden más a hosszát is.
        var suffix = seconds == capture.LongClipSeconds ? string.Empty : $"_{seconds}s";

        return await RunAsync(
            service,
            () => service.SaveReplayAsync(seconds, suffix, cancellationToken),
            $"Az utolsó {seconds} másodperc mentése elindult.");
    }

    private static async Task<IResult> GrantPermissionAsync(
        BuiltInCaptureHostedService service,
        CancellationToken cancellationToken)
    {
        var (ok, message) = await service.GrantScreenPermissionAsync(cancellationToken);
        return Results.Ok(new CaptureActionResultDto(ok, message, service.GetStatus()));
    }

    private static async Task<IResult> RunAsync(BuiltInCaptureHostedService service, Func<Task> action, string successMessage)
    {
        try
        {
            await action();
            return Results.Ok(new CaptureActionResultDto(true, successMessage, service.GetStatus()));
        }
        catch (CaptureEngineException error)
        {
            return Results.Problem(title: "Beépített rögzítő", detail: error.Message, statusCode: StatusCodes.Status409Conflict);
        }
    }
}
