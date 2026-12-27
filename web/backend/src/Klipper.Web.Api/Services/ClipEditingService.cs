using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Settings;
using Klipper.Web.Api.Contracts;
using static Klipper.Web.Api.Services.WorkspacePaths;

namespace Klipper.Web.Api.Services;

public sealed class ClipEditingService(
    IAppSettingsStore settingsStore,
    IClipAnnotationStore annotationStore,
    IClipTrimService clipTrimService,
    IClipTrashService clipTrashService,
    IHashService hashService,
    IClipThumbnailService thumbnailService,
    ClipCatalog catalog,
    SourceRootChangeMonitor changeMonitor,
    MergeUndoHistory? mergeHistory = null,
    ClipSubjectLearningStore? subjectLearning = null,
    TrimUndoStore? trimUndo = null)
{
    public async Task SaveAnnotationAsync(
        SaveAnnotationRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);
        var trimmedName = request.CustomName.Trim();

        if (string.IsNullOrWhiteSpace(trimmedName))
        {
            throw new InvalidOperationException("A klip neve nem lehet üres.");
        }

        var clip = await catalog.ResolveClipAsync(request.RelativePath, cancellationToken);

        var annotation = new ClipAnnotation(
            clip.RelativePath,
            trimmedName,
            DateTimeOffset.UtcNow,
            request.UploaderTagId,
            request.SubjectTagId);

        var activeRoot = settings.GetActiveSourceRootPath();
        await annotationStore.SaveAsync(activeRoot, annotation, cancellationToken);
        if (request.LearnSubject && subjectLearning is not null)
        {
            await subjectLearning.RecordCorrectionAsync(settings, clip, request.SubjectTagId);
        }

        changeMonitor.MarkChanged("annotation-saved");
    }

    public async Task ClearAnnotationAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var activeRoot = settings.GetActiveSourceRootPath();
        await annotationStore.DeleteAsync(activeRoot, relativePath.Trim(), cancellationToken);
        changeMonitor.MarkChanged("annotation-cleared");
    }

    public async Task<RenameClipResultDto> RenameClipAsync(
        RenameClipRequest request,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var activeRoot = settings.GetActiveSourceRootPath();
        var clip = await catalog.ResolveClipAsync(request.RelativePath, cancellationToken);
        var nextFileName = BuildRenamedFileName(request.NewFileName, clip.FileName);
        var targetPath = Path.Combine(Path.GetDirectoryName(clip.FullPath) ?? activeRoot, nextFileName);

        if (IsSamePath(clip.FullPath, targetPath))
        {
            return new RenameClipResultDto(
                OldRelativePath: clip.RelativePath,
                NewRelativePath: clip.RelativePath,
                NewFileName: clip.FileName);
        }

        if (File.Exists(targetPath) || ClipSubjectLearningStore.HasOrigin(targetPath))
        {
            throw new InvalidOperationException($"Már létezik egy klip ezzel a névvel: {nextFileName}");
        }

        if (RequiresCaseOnlyRename(clip.FullPath, targetPath))
        {
            var tempPath = Path.Combine(
                Path.GetDirectoryName(clip.FullPath) ?? activeRoot,
                $"{Guid.NewGuid():N}{clip.Extension}");

            File.Move(clip.FullPath, tempPath);
            File.Move(tempPath, targetPath);
        }
        else
        {
            File.Move(clip.FullPath, targetPath);
        }

        var newRelativePath = NormalizeDirectoryRelativePath(
            Path.GetRelativePath(activeRoot, targetPath));

        await MoveAnnotationAsync(activeRoot, clip.RelativePath, newRelativePath, cancellationToken);
        subjectLearning?.MoveOrigin(clip.FullPath, targetPath);
        mergeHistory?.RenameOutput(clip.FullPath, targetPath, newRelativePath);
        trimUndo?.Rename(activeRoot, clip.RelativePath, newRelativePath);
        changeMonitor.MarkChanged("clip-renamed");

        return new RenameClipResultDto(
            OldRelativePath: clip.RelativePath,
            NewRelativePath: newRelativePath,
            NewFileName: nextFileName);
    }

    public async Task DeleteClipAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var settings = await settingsStore.LoadAsync(cancellationToken);
        EnsureSourceRootConfigured(settings);

        var clip = await catalog.ResolveClipAsync(relativePath, cancellationToken);

        if (File.Exists(clip.FullPath))
        {
            await clipTrashService.MoveToTrashAsync(clip.FullPath, cancellationToken);
        }

        // A vágás előtti eredeti is a kukába megy, hogy ne maradjon árván a lemezen.
        if (trimUndo is not null)
        {
            await trimUndo.DiscardAsync(clip.RootPath, clip.RelativePath);
        }

        // Keep the title and tags so restoring the clip from the trash restores them too.
        changeMonitor.MarkChanged("clip-deleted");
    }

    public async Task<TrimClipResultDto> TrimClipAsync(
        TrimClipRequest request,
        CancellationToken cancellationToken = default)
    {
        var clip = await catalog.ResolveClipAsync(request.RelativePath, cancellationToken);

        // Az első vágáskor az eredeti fájl megmarad, hogy a vágás visszavonható legyen.
        // Ha a klipnek már van mentett eredetije, az marad érvényben: a visszavonás
        // mindig a vágatlan felvételt hozza vissza, akárhányszor vágták újra.
        string? backupPath = null;
        if (trimUndo is not null)
        {
            await trimUndo.PruneAsync(clip.RootPath, cancellationToken);
            if (trimUndo.Find(clip.RootPath, clip.RelativePath) is null)
            {
                backupPath = TrimUndoStore.ReserveBackupPath(clip);
            }
        }

        var result = await clipTrimService.TrimAsync(
            new ClipTrimRequest(
                clip,
                request.KeepStartSeconds,
                request.KeepEndSeconds,
                request.RemoveMiddleStartSeconds,
                request.RemoveMiddleEndSeconds,
                KeepOriginalAtPath: backupPath),
            cancellationToken);

        if (trimUndo is not null && backupPath is not null && File.Exists(backupPath))
        {
            trimUndo.Add(clip.RootPath, new TrimUndoEntry(
                clip.RelativePath,
                Path.GetFileName(backupPath),
                result.OriginalDurationSeconds,
                clip.SizeBytes,
                trimUndo.Now));
        }

        changeMonitor.MarkContentChanged(clip.FullPath);
        await hashService.InvalidateAsync(clip.FullPath, CancellationToken.None);
        await thumbnailService.InvalidateAsync(clip, CancellationToken.None);
        return new TrimClipResultDto(
            clip.RelativePath,
            result.OriginalDurationSeconds,
            result.OutputDurationSeconds,
            result.OutputSizeBytes,
            CanRevert: trimUndo?.Find(clip.RootPath, clip.RelativePath) is not null);
    }

    public async Task<RevertTrimResultDto> RevertTrimAsync(
        string relativePath,
        CancellationToken cancellationToken = default)
    {
        var clip = await catalog.ResolveClipAsync(relativePath, cancellationToken);
        var entry = trimUndo?.Find(clip.RootPath, clip.RelativePath)
            ?? throw new InvalidOperationException(
                $"Ehhez a kliphez nincs visszaállítható eredeti. A vágás előtti fájl {TrimUndoStore.Retention.Days} napig marad meg.");
        var backupPath = trimUndo!.GetBackupPath(clip.RootPath, entry);

        // Két átnevezés ugyanazon a meghajtón: a vágott változat félreáll, az eredeti
        // visszakerül a helyére. A klip így egy pillanatra sem vész el.
        var asidePath = Path.Combine(
            TrimUndoStore.GetFolderPath(clip.RootPath),
            $"{Path.GetFileNameWithoutExtension(entry.BackupFileName).Replace("(eredeti ", "(vágott ")}{clip.Extension}");
        await MoveWhenFreeAsync(clip.FullPath, asidePath);
        try
        {
            File.Move(backupPath, clip.FullPath);
        }
        catch
        {
            File.Move(asidePath, clip.FullPath);
            throw;
        }

        // A vágott változat a kukába kerül, onnan még visszahozható. Ha a kuka nem
        // érhető el, töröljük: az eredetiből bármikor újra elkészíthető.
        try
        {
            await clipTrashService.MoveToTrashAsync(asidePath, CancellationToken.None);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            try { File.Delete(asidePath); }
            catch (Exception deleteError) when (deleteError is IOException or UnauthorizedAccessException) { }
        }

        // A bejegyzés a végén törlődik, így a kiürült mentésmappa is eltűnik.
        trimUndo.Remove(clip.RootPath, clip.RelativePath);

        changeMonitor.MarkContentChanged(clip.FullPath);
        await hashService.InvalidateAsync(clip.FullPath, CancellationToken.None);
        await thumbnailService.InvalidateAsync(clip, CancellationToken.None);
        return new RevertTrimResultDto(clip.RelativePath, entry.OriginalDurationSeconds);
    }

    // Windows alatt a lejátszó még egy pillanatig foghatja a fájlt, miután a böngésző
    // elengedte: rövid ideig újrapróbáljuk, mielőtt hibát jeleznénk.
    private static async Task MoveWhenFreeAsync(string from, string to)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(from, to);
                return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                if (attempt >= 10 || !File.Exists(from) || File.Exists(to))
                {
                    throw new InvalidOperationException(
                        $"A klip fájlja éppen használatban van, ezért nem cserélhető le. Állítsd meg a videót, és próbáld újra. ({error.Message})",
                        error);
                }

                await Task.Delay(200);
            }
        }
    }

    private async Task MoveAnnotationAsync(
        string sourceRootPath,
        string oldRelativePath,
        string newRelativePath,
        CancellationToken cancellationToken)
    {
        var annotations = await annotationStore.LoadAsync(sourceRootPath, cancellationToken);
        if (!annotations.TryGetValue(oldRelativePath, out var annotation))
        {
            return;
        }

        await annotationStore.DeleteAsync(sourceRootPath, oldRelativePath, cancellationToken);
        await annotationStore.SaveAsync(
            sourceRootPath,
            annotation with
            {
                ClipRelativePath = newRelativePath,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            },
            cancellationToken);
    }
}
