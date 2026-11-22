using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;

namespace Klipper.Web.Api.Endpoints;

public static class SystemEndpoints
{
    private static readonly HttpClient VatiVisionHttpClient = new()
    {
        Timeout = TimeSpan.FromSeconds(3),
    };

    public static RouteGroupBuilder MapSystemEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/system/health", () => Results.Ok(new { status = "ok" }))
            .WithName("Health")
            .WithOpenApi();

        group.MapPost("/system/vativision/share", ShareWithVatiVisionAsync)
            .WithName("ShareWithVatiVision")
            .WithOpenApi();

        group.MapGet("/events/source-root", StreamSourceRootEventsAsync)
            .WithName("SourceRootEvents")
            .ExcludeFromDescription();

        return group;
    }

    private static async Task<IResult> ShareWithVatiVisionAsync(CancellationToken cancellationToken)
    {
        try
        {
            var jsonPayload = JsonSerializer.Serialize(new
            {
                titleQuery = "Klipper Pro",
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
