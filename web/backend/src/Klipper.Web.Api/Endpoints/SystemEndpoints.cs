using System.Text.Json;
using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;

namespace Klipper.Web.Api.Endpoints;

public static class SystemEndpoints
{
    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/system/health", () => Results.Ok(new { status = "ok" }))
            .WithName("Health")
            .WithOpenApi();

        group.MapGet("/events/source-root", StreamSourceRootEventsAsync)
            .WithName("SourceRootEvents")
            .ExcludeFromDescription();

        return group;
    }

    private static async Task StreamSourceRootEventsAsync(
        HttpContext httpContext,
        SourceRootChangeMonitor changeMonitor,
        ClientPresenceTracker presence,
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

            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);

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
