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

        group.MapGet("/workspace/profiles", GetProfilesAsync)
            .WithName("GetUploaderProfiles")
            .WithOpenApi();

        group.MapPost("/workspace/profiles", CreateProfileAsync)
            .WithName("CreateUploaderProfile")
            .WithOpenApi();

        group.MapPut("/workspace/profiles/active", SelectActiveProfileAsync)
            .WithName("SelectActiveUploaderProfile")
            .WithOpenApi();

        group.MapDelete("/workspace/profiles", DeleteProfileAsync)
            .WithName("DeleteUploaderProfile")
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

        group.MapPost("/workspace/export/cancel", (ExportProgressTracker progress) =>
            {
                progress.Cancel();
                return Results.Ok(progress.Current);
            })
            .WithName("CancelExport")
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

        group.MapPost("/workspace/clips/trim/undo", RevertTrimAsync)
            .WithName("RevertTrim")
            .WithOpenApi();

        group.MapPost("/workspace/clips/merge/preview", PreviewMergeAsync);
        group.MapPost("/workspace/clips/merge", MergeClipsAsync);
        group.MapGet("/workspace/clips/merge/undo", (ClipMergeWorkflow merge) => merge.UndoStatus() is { } status
            ? Results.Ok(status) : (IResult)Results.Content("null", "application/json"));
        group.MapPost("/workspace/clips/merge/undo", UndoMergeAsync);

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
        WorkspaceOperationCoordinator operations,
        CancellationToken cancellationToken)
    {
        try
        {
            using var operation = operations.Begin();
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
        WorkspaceOperationCoordinator operations,
        IHostApplicationLifetime lifetime,
        CancellationToken requestCancellationToken)
    {
        var ownsOperation = false;
        var cancellationToken = CancellationToken.None;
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
            // A felhasználó leállítógombja és az alkalmazás leállítása szakíthatja meg.
            using var exclusiveOperation = operations.Begin();
            using var operation = presence.TrackOperation();
            cancellationToken = progress.Begin(lifetime.ApplicationStopping);
            ownsOperation = true;
            for (var seconds = 5; seconds > 0; seconds--)
            {
                progress.Report(new Klipper.Core.Models.ClipExportProgress(
                    "waiting", $"Indítás {seconds} másodperc múlva… A leállítógombbal megszakítható.", 0, 0, 0));
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken);
            }
            var response = await workspaceService.ExportNamedClipsAsync(
                forceLocalExport,
                uploaderTagId,
                subjectTagId,
                cancellationToken,
                progress);
            progress.Finish(response.FailedCount == 0,
                response.FailedCount == 0 ? null : $"{response.FailedCount} klipnél hiba történt.");
            return Results.Ok(response);
        }
        catch (OperationCanceledException) when (ownsOperation && cancellationToken.IsCancellationRequested)
        {
            progress.FinishCancelled();
            return Results.Content("null", "application/json");
        }
        catch (Exception exception)
        {
            if (ownsOperation) progress.Finish(false, exception.Message);
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> RenameClipAsync(
        RenameClipRequest request,
        ClipWorkspaceService workspaceService,
        WorkspaceOperationCoordinator operations,
        CancellationToken cancellationToken)
    {
        try
        {
            using var operation = operations.Begin();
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
        WorkspaceOperationCoordinator operations,
        CancellationToken cancellationToken)
    {
        try
        {
            using var operation = operations.Begin();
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
        WorkspaceOperationCoordinator operations,
        IHostApplicationLifetime lifetime)
    {
        try
        {
            using var exclusiveOperation = operations.Begin();
            using var operation = presence.TrackOperation();
            var response = await workspaceService.TrimClipAsync(request, lifetime.ApplicationStopping);
            return Results.Ok(response);
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> RevertTrimAsync(
        RevertTrimRequest request,
        ClipWorkspaceService workspaceService,
        ClientPresenceTracker presence,
        WorkspaceOperationCoordinator operations,
        IHostApplicationLifetime lifetime)
    {
        try
        {
            using var exclusiveOperation = operations.Begin();
            using var operation = presence.TrackOperation();
            var response = await workspaceService.RevertTrimAsync(request.RelativePath, lifetime.ApplicationStopping);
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

    private static async Task<IResult> PreviewMergeAsync(MergeClipsRequest request, ClipMergeWorkflow merge,
        WorkspaceOperationCoordinator operations, ClientPresenceTracker presence, CancellationToken ct)
    {
        try
        {
            using var exclusive = operations.Begin();
            using var active = presence.TrackOperation();
            return Results.Ok(await merge.PreviewAsync(request, ct));
        }
        catch (Exception e) { return ToProblem(e); }
    }

    private static async Task<IResult> MergeClipsAsync(MergeClipsRequest request, ClipMergeWorkflow merge,
        WorkspaceOperationCoordinator operations, ClientPresenceTracker presence, IHostApplicationLifetime lifetime)
    {
        try
        {
            using var exclusive = operations.Begin();
            using var active = presence.TrackOperation();
            return Results.Ok(await merge.MergeAsync(request, lifetime.ApplicationStopping));
        }
        catch (Exception e) { return ToProblem(e); }
    }

    private static async Task<IResult> UndoMergeAsync(UndoMergeRequest request, ClipMergeWorkflow merge,
        WorkspaceOperationCoordinator operations, ClientPresenceTracker presence, IHostApplicationLifetime lifetime)
    {
        try
        {
            using var exclusive = operations.Begin();
            using var active = presence.TrackOperation();
            return Results.Ok(await merge.UndoAsync(request.Id, lifetime.ApplicationStopping));
        }
        catch (Exception e) { return ToProblem(e); }
    }

    private static async Task<IResult> GetProfilesAsync(
        UploaderProfileService profiles,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await profiles.GetProfilesAsync(cancellationToken));
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> CreateProfileAsync(
        CreateUploaderProfileRequest request,
        UploaderProfileService profiles,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await profiles.CreateProfileAsync(request, cancellationToken));
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> SelectActiveProfileAsync(
        SelectUploaderProfileRequest request,
        UploaderProfileService profiles,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await profiles.SelectActiveProfileAsync(request, cancellationToken));
        }
        catch (Exception exception)
        {
            return ToProblem(exception);
        }
    }

    private static async Task<IResult> DeleteProfileAsync(
        string name,
        UploaderProfileService profiles,
        CancellationToken cancellationToken)
    {
        try
        {
            return Results.Ok(await profiles.DeleteProfileAsync(name, cancellationToken));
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
            WorkspaceBusyException => StatusCodes.Status409Conflict,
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
