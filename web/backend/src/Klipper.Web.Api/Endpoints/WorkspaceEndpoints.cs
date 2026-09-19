using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;

namespace Klipper.Web.Api.Endpoints;

public static class WorkspaceEndpoints
{
    public static RouteGroupBuilder MapWorkspaceEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/workspace", GetWorkspaceAsync)
            .WithName("GetWorkspace")
            .WithOpenApi();

        group.MapPut("/workspace/settings", UpdateSettingsAsync)
            .WithName("UpdateSettings")
            .WithOpenApi();

        group.MapPut("/workspace/annotations", SaveAnnotationAsync)
            .WithName("SaveAnnotation")
            .WithOpenApi();

        group.MapDelete("/workspace/annotations", ClearAnnotationAsync)
            .WithName("ClearAnnotation")
            .WithOpenApi();

        group.MapPost("/workspace/export", ExportAsync)
            .WithName("ExportNamedClips")
            .WithOpenApi();

        group.MapGet("/workspace/export/progress", (ExportProgressTracker progress) =>
                Results.Ok(progress.Current))
            .WithName("GetExportProgress")
            .WithOpenApi();

        group.MapPost("/workspace/sync-metadata", SyncMetadataAsync)
            .WithName("SyncMetadata")
            .WithOpenApi();

        group.MapPut("/workspace/clips/rename", RenameClipAsync)
            .WithName("RenameClip")
            .WithOpenApi();

        group.MapPost("/workspace/clips/trim", TrimClipAsync)
            .WithName("TrimClip")
            .WithOpenApi();

        group.MapDelete("/workspace/clips", DeleteClipAsync)
            .WithName("DeleteClip")
            .WithOpenApi();

        return group;
    }

    private static async Task<IResult> GetWorkspaceAsync(
        string? folder,
        int page,
        int pageSize,
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await workspaceService.GetWorkspaceStateAsync(folder, page, pageSize, cancellationToken);
            return Results.Ok(response);
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> UpdateSettingsAsync(
        UpdateSettingsRequest request,
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await workspaceService.UpdateSettingsAsync(request, cancellationToken);
            return Results.Ok(response);
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> SaveAnnotationAsync(
        SaveAnnotationRequest request,
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            await workspaceService.SaveAnnotationAsync(request, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> ClearAnnotationAsync(
        string relativePath,
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            await workspaceService.ClearAnnotationAsync(relativePath, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> ExportAsync(
        Microsoft.AspNetCore.Http.HttpRequest httpRequest,
        ClipWorkspaceService workspaceService,
        ClientPresenceTracker presence,
        ExportProgressTracker progress,
        IHostApplicationLifetime lifetime,
        CancellationToken requestCancellationToken)
    {
        try
        {
            var forceLocalExport = false;
            int? uploaderTagId = null;
            int? subjectTagId = null;

            if (httpRequest.HasJsonContentType())
            {
                var request = await httpRequest.ReadFromJsonAsync<ExportRequestDto>(requestCancellationToken);
                forceLocalExport = request?.ForceLocalExport ?? false;
                uploaderTagId = request?.UploaderTagId;
                subjectTagId = request?.SubjectTagId;
            }

            // A HTTP-kérés megszakadása (bezárt/újratöltött böngészőfül) nem
            // hagyhat félbe egy már elindított exportot vagy batch-feltöltést.
            // Csak a teljes alkalmazás szabályos leállítása szakíthatja meg.
            using var operation = presence.TrackOperation();
            progress.Begin();
            var response = await workspaceService.ExportNamedClipsAsync(
                forceLocalExport,
                uploaderTagId,
                subjectTagId,
                lifetime.ApplicationStopping,
                progress);
            progress.Finish(response.FailedCount == 0,
                response.FailedCount == 0 ? null : $"{response.FailedCount} klipnél hiba történt.");
            return Results.Ok(response);
        }
        catch (Exception exception)
        {
            progress.Finish(false, exception.Message);
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> RenameClipAsync(
        RenameClipRequest request,
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await workspaceService.RenameClipAsync(request, cancellationToken);
            return Results.Ok(response);
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> DeleteClipAsync(
        string relativePath,
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            await workspaceService.DeleteClipAsync(relativePath, cancellationToken);
            return Results.NoContent();
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> TrimClipAsync(
        TrimClipRequest request,
        ClipWorkspaceService workspaceService,
        ClientPresenceTracker presence,
        IHostApplicationLifetime lifetime)
    {
        try
        {
            if (presence.ActiveOperations > 0)
            {
                throw new InvalidOperationException("Másik export vagy vágás még folyamatban van.");
            }

            using var operation = presence.TrackOperation();
            var response = await workspaceService.TrimClipAsync(request, lifetime.ApplicationStopping);
            return Results.Ok(response);
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> SyncMetadataAsync(
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            await workspaceService.SyncMetadataAsync(cancellationToken);
            return Results.Ok();
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static IResult ToProblem(Exception exception)
    {
        var statusCode = exception switch
        {
            KeyNotFoundException => StatusCodes.Status404NotFound,
            InvalidOperationException => StatusCodes.Status400BadRequest,
            DirectoryNotFoundException => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status500InternalServerError
        };

        return Results.Problem(
            title: "Klipper API hiba",
            detail: exception.Message,
            statusCode: statusCode);
    }
}
