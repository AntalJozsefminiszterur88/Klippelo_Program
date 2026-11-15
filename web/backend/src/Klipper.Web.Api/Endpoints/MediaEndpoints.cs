using Klipper.Web.Api.Services;

namespace Klipper.Web.Api.Endpoints;

public static class MediaEndpoints
{
    public static RouteGroupBuilder MapMediaEndpoints(this RouteGroupBuilder group)
    {
        group.MapGet("/media/clip", StreamClipAsync)
            .WithName("StreamClip")
            .WithOpenApi();

        group.MapGet("/media/thumbnail", GetThumbnailAsync)
            .WithName("GetThumbnail")
            .WithOpenApi();

        return group;
    }

    private static async Task<IResult> StreamClipAsync(
        string relativePath,
        bool? preview,
        ClipWorkspaceService workspaceService,
        ClipPreviewService previewService,
        CancellationToken cancellationToken)
    {
        try
        {
            var (filePath, contentType) = await workspaceService.ResolveClipStreamAsync(relativePath, cancellationToken);
            if (preview == true)
            {
                var previewPath = await previewService.GetPreviewPathAsync(filePath, cancellationToken);
                if (previewPath != filePath) contentType = "video/mp4";
                filePath = previewPath;
            }
            return Results.File(filePath, contentType, enableRangeProcessing: true);
        }
        catch (Exception exception)
        {
            return Results.Problem(
                title: "Klip stream hiba",
                detail: exception.Message,
                statusCode: exception is KeyNotFoundException
                    ? StatusCodes.Status404NotFound
                    : StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<IResult> GetThumbnailAsync(
        string relativePath,
        ClipWorkspaceService workspaceService,
        CancellationToken cancellationToken)
    {
        try
        {
            var thumbnailPath = await workspaceService.ResolveThumbnailPathAsync(relativePath, cancellationToken);
            if (string.IsNullOrWhiteSpace(thumbnailPath) || !File.Exists(thumbnailPath))
            {
                return Results.NotFound();
            }

            return Results.File(thumbnailPath, "image/jpeg");
        }
        catch (Exception exception)
        {
            return Results.Problem(
                title: "Thumbnail hiba",
                detail: exception.Message,
                statusCode: exception is KeyNotFoundException
                    ? StatusCodes.Status404NotFound
                    : StatusCodes.Status400BadRequest);
        }
    }
}
