using System.Globalization;
using Klipper.Core.Abstractions;
using Klipper.Core.Models;
using Klipper.Infrastructure.Media;
using Klipper.Infrastructure.Scanning;
using Klipper.Infrastructure.Settings;
using Klipper.Infrastructure.Utilities;
using Klipper.Web.Api.Contracts;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

// All media here is generated test material; no user's clips or system trash are used.
public sealed class ClipMergeTests : IAsyncLifetime
{
    private readonly string root = Path.Combine(Path.GetTempPath(), "klipper-merge-tests", Guid.NewGuid().ToString("N"));
    private readonly ClipMergeMediaService media = new();
    private string Original => Path.Combine(root, "original.mp4");

    public async Task InitializeAsync()
    {
        Directory.CreateDirectory(root);
        await MediaProcessRunner.RunAsync("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30:duration=12",
            "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=48000:duration=12", "-c:v", "libx264", "-threads", "2",
            "-g", "30", "-bf", "2", "-pix_fmt", "yuv420p", "-c:a", "aac", Original]);
    }
    public Task DisposeAsync() { Directory.Delete(root, true); return Task.CompletedTask; }

    private async Task<ClipFile> Segment(double start, double duration, string? suffix = null)
    {
        var end = new DateTime(2026, 11, 15, 12, 0, 0).AddSeconds(start + duration);
        var file = $"Replay {end:yyyy-MM-dd_HH-mm-ss}{suffix}.mp4";
        var path = Path.Combine(root, file);
        await MediaProcessRunner.RunAsync("ffmpeg", ["-v", "error", "-ss", F(start), "-i", Original,
            "-t", F(duration), "-c", "copy", path]);
        File.SetLastWriteTimeUtc(path, end.ToUniversalTime());
        return await new FileSystemClipBrowserService().GetClipAsync(root, file);
    }

    [Fact]
    public async Task Overlap_IsAlignedFromPackets_RegardlessOfSelectionOrder_AndDecodesContinuously()
    {
        var first = await Segment(2, 4);
        var second = await Segment(4, 4);
        var plan = await media.PlanAsync([second, first]);
        Assert.Equal(first.RelativePath, plan.Parts[0].Input.Clip.RelativePath);
        Assert.InRange(plan.RemovedOverlap, 1.9, 2.3);
        Assert.InRange(plan.Duration, 5.9, 6.3);
        var output = Path.Combine(root, "merged.tmp");
        await media.RenderAsync(plan, output);
        // Similarity against the original continuous sequence verifies the join,
        // rather than merely checking that a file with the right length exists.
        var stats = Path.Combine(root, "ssim.txt");
        await MediaProcessRunner.RunAsync("ffmpeg", ["-v", "error", "-threads", "2", "-i", Original,
            "-threads", "2", "-i", output, "-filter_complex_threads", "1", "-filter_complex",
            $"[0:v]trim=start=2:end=8,setpts=PTS-STARTPTS[a];[1:v]setpts=PTS-STARTPTS[b];[a][b]ssim=shortest=1:stats_file={stats}",
            "-an", "-f", "null", "-"]);
        var scores = (await File.ReadAllLinesAsync(stats)).Select(line =>
            double.Parse(line.Split("All:")[1].Split(' ')[0], CultureInfo.InvariantCulture)).ToArray();
        Assert.True(scores.Length > 170);
        Assert.True(scores.Average() > 0.97, $"SSIM: {scores.Average()}");
        Assert.True(File.Exists(first.FullPath));
        Assert.True(File.Exists(second.FullPath));
    }

    [Fact]
    public async Task ContainedClip_IsOnlyKeptOnce_EvenWhenItWasSavedEarlier()
    {
        var inner = await Segment(3, 2);
        var outer = await Segment(0, 8);
        var plan = await media.PlanAsync([inner, outer]);
        Assert.Equal(outer.RelativePath, plan.Parts[0].Input.Clip.RelativePath);
        Assert.InRange(plan.Duration, 7.9, 8.3);
        Assert.InRange(plan.Parts[1].KeepSeconds, 0, 0.001);
        await media.RenderAsync(plan, Path.Combine(root, "contained.tmp"));
    }

    [Fact]
    public async Task ThreeClips_CanChainOverlaps_OrSkipRealGaps()
    {
        var a = await Segment(0, 3);
        var b = await Segment(2, 3);
        var c = await Segment(8, 3);
        var plan = await media.PlanAsync([c, b, a]);
        Assert.InRange(plan.Duration, 7.9, 8.4);
        Assert.InRange(plan.RemovedGaps, 2.7, 3.1);
        Assert.Equal(c.ModifiedAtUtc, plan.RecordedAtUtc);
        await media.RenderAsync(plan, Path.Combine(root, "with-gap.tmp"));
    }

    [Fact]
    public async Task UnverifiableOverlap_AndDuplicateSelection_AreRejectedWithoutChangingFiles()
    {
        var a = await Segment(0, 4);
        var b = await Segment(8, 3);
        var badDatePath = Path.Combine(root, "unrelated.mp4");
        File.Move(b.FullPath, badDatePath);
        File.SetLastWriteTimeUtc(badDatePath, a.ModifiedAtUtc.UtcDateTime);
        b = await new FileSystemClipBrowserService().GetClipAsync(root, "unrelated.mp4");
        await Assert.ThrowsAsync<InvalidOperationException>(() => media.PlanAsync([a, b]));
        await Assert.ThrowsAsync<InvalidOperationException>(() => media.PlanAsync([a, a]));
        Assert.True(File.Exists(a.FullPath)); Assert.True(File.Exists(b.FullPath));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MergeAndUndo_PreserveBytesNamesTagsAndChronology_AndForgetOnRestart(bool trashFails)
    {
        var a = await Segment(1, 4);
        var b = await Segment(3, 4);
        var settings = new Settings(new(root, root, ""));
        var store = new JsonClipAnnotationStore(new AppDataPaths(Path.Combine(root, "appdata")));
        var originalAnnotation = new ClipAnnotation(a.RelativePath, "My original title", DateTimeOffset.UtcNow, 36, 98);
        await store.SaveAsync(root, originalAnnotation);
        var beforeA = await File.ReadAllBytesAsync(a.FullPath);
        var beforeB = await File.ReadAllBytesAsync(b.FullPath);
        var trash = new FakeTrash { Fail = trashFails };
        using var history = new MergeUndoHistory();
        using var monitor = new SourceRootChangeMonitor(settings);
        var catalog = new ClipCatalog(settings, new FileSystemClipBrowserService(), store);
        var workflow = new ClipMergeWorkflow(catalog, settings, store, trash, media, history, monitor);
        Assert.Null(workflow.UndoStatus());
        var result = await workflow.MergeAsync(new([b.RelativePath, a.RelativePath], "Merged title"), default);
        var mergedPath = Path.Combine(root, result.RelativePath);
        Assert.True(File.Exists(mergedPath));
        Assert.Equal(trashFails, File.Exists(a.FullPath));
        Assert.Equal(trashFails ? 2 : 0, result.Warnings.Count);
        Assert.Equal(b.ModifiedAtUtc.UtcDateTime, File.GetLastWriteTimeUtc(mergedPath));
        var metadata = await MediaProcessRunner.RunAsync("ffprobe", ["-v", "error", "-show_entries", "format_tags=creation_time", "-of", "csv=p=0", mergedPath]);
        Assert.Equal(b.ModifiedAtUtc, DateTimeOffset.Parse(metadata.Trim(), CultureInfo.InvariantCulture));
        var saved = (await store.LoadAsync(root))[result.RelativePath];
        Assert.Equal("Merged title", saved.CustomName); Assert.Equal(36, saved.UploaderTagId); Assert.Equal(98, saved.SubjectTagId);
        using (var restarted = new MergeUndoHistory())
        {
            var freshWorkflow = new ClipMergeWorkflow(catalog, settings, store, trash, media, restarted, monitor);
            Assert.Null(freshWorkflow.UndoStatus());
            await Assert.ThrowsAsync<InvalidOperationException>(() => freshWorkflow.UndoAsync(result.UndoId, default));
        }
        Assert.Equal(result.UndoId, workflow.UndoStatus()!.Id);
        trash.Fail = false;
        await workflow.UndoAsync(result.UndoId, default);
        Assert.Equal(beforeA, await File.ReadAllBytesAsync(a.FullPath));
        Assert.Equal(beforeB, await File.ReadAllBytesAsync(b.FullPath));
        Assert.Equal(a.ModifiedAtUtc.UtcDateTime, File.GetLastWriteTimeUtc(a.FullPath));
        Assert.Equal(originalAnnotation, (await store.LoadAsync(root))[a.RelativePath]);
        Assert.False(File.Exists(mergedPath));
        Assert.Null(workflow.UndoStatus());
        Assert.True(File.Exists(mergedPath + ".trashed"));
    }

    [Fact]
    public async Task Undo_TracksRenamedOutput_AndRollsBackWhenTrashFails()
    {
        var a = await Segment(0, 3); var b = await Segment(2, 3);
        var settings = new Settings(new(root, root, ""));
        var store = new JsonClipAnnotationStore(new AppDataPaths(Path.Combine(root, "appdata")));
        using var history = new MergeUndoHistory(); using var monitor = new SourceRootChangeMonitor(settings);
        var trash = new FakeTrash();
        var workflow = new ClipMergeWorkflow(new(settings, new FileSystemClipBrowserService(), store), settings, store,
            trash, media, history, monitor);
        var result = await workflow.MergeAsync(new([a.RelativePath, b.RelativePath]), default);
        var renamed = Path.Combine(root, "renamed.mp4");
        File.Move(Path.Combine(root, result.RelativePath), renamed);
        history.RenameOutput(Path.Combine(root, result.RelativePath), renamed, "renamed.mp4");
        trash.Fail = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.UndoAsync(result.UndoId, default));
        Assert.False(File.Exists(a.FullPath)); Assert.False(File.Exists(b.FullPath));
        Assert.True(File.Exists(renamed)); Assert.NotNull(workflow.UndoStatus());
        trash.Fail = false;
        await workflow.UndoAsync(result.UndoId, default);
        Assert.True(File.Exists(a.FullPath)); Assert.True(File.Exists(b.FullPath));
        Assert.False(File.Exists(renamed)); Assert.Null(workflow.UndoStatus());
    }

    [Fact]
    public async Task Undo_RefusesToOverwriteNewContent()
    {
        var a = await Segment(0, 3); var b = await Segment(2, 3);
        var settings = new Settings(new(root, root, ""));
        var store = new JsonClipAnnotationStore(new AppDataPaths(Path.Combine(root, "appdata")));
        using var history = new MergeUndoHistory(); using var monitor = new SourceRootChangeMonitor(settings);
        var workflow = new ClipMergeWorkflow(new(settings, new FileSystemClipBrowserService(), store), settings, store,
            new FakeTrash(), media, history, monitor);
        var result = await workflow.MergeAsync(new([a.RelativePath, b.RelativePath]), default);
        await File.WriteAllTextAsync(a.FullPath, "new unrelated content");
        await Assert.ThrowsAsync<InvalidOperationException>(() => workflow.UndoAsync(result.UndoId, default));
        Assert.Equal("new unrelated content", await File.ReadAllTextAsync(a.FullPath));
        Assert.True(File.Exists(Path.Combine(root, result.RelativePath)));
        Assert.NotNull(workflow.UndoStatus());
    }

    [Fact]
    public async Task MediaThreading_AndMergeBuildArguments_ScaleWithProcessorCount()
    {
        Assert.Equal(1, MediaThreading.EncoderThreads(1));
        Assert.Equal(4, MediaThreading.EncoderThreads(4));
        Assert.Equal(16, MediaThreading.EncoderThreads(16));
        Assert.Equal(16, MediaThreading.EncoderThreads(32));

        Assert.Equal(16, MediaThreading.FilterThreads(16));
        Assert.Equal(16, MediaThreading.DecoderThreads(16, inputCount: 1));
        Assert.Equal(8, MediaThreading.DecoderThreads(16, inputCount: 2));
        Assert.Equal(4, MediaThreading.DecoderThreads(16, inputCount: 4));
        Assert.Equal(2, MediaThreading.DecoderThreads(16, inputCount: 24));
        Assert.Equal(1, MediaThreading.DecoderThreads(1, inputCount: 4));

        Assert.Equal(1, MediaThreading.ParallelTaskLimit(1, 5));
        Assert.Equal(4, MediaThreading.ParallelTaskLimit(4, 10));
        Assert.Equal(3, MediaThreading.ParallelTaskLimit(16, 3));
        Assert.Equal(8, MediaThreading.ParallelTaskLimit(32, 24));

        var a = await Segment(0, 3);
        var b = await Segment(2, 3);
        var plan = await media.PlanAsync([a, b]);
        var renderArgs = ClipMergeMediaService.BuildRenderArguments(plan, Path.Combine(root, "out.mp4"), processorCount: 16).ToList();

        var filterThreadsIdx = renderArgs.IndexOf("-filter_complex_threads");
        Assert.True(filterThreadsIdx >= 0);
        Assert.Equal("16", renderArgs[filterThreadsIdx + 1]);

        var firstInputIdx = renderArgs.IndexOf("-i");
        Assert.Equal(["-threads", "8"], renderArgs.Skip(firstInputIdx - 2).Take(2).ToArray());

        var encoderIdx = renderArgs.IndexOf("-c:v");
        Assert.Equal("libx264", renderArgs[encoderIdx + 1]);
        Assert.Equal("-threads", renderArgs[encoderIdx + 2]);
        Assert.Equal("16", renderArgs[encoderIdx + 3]);

        var verifyArgs = ClipMergeMediaService.BuildVerifyArguments(Path.Combine(root, "out.mp4"), processorCount: 16).ToList();
        var verifyThreadsIdx = verifyArgs.IndexOf("-threads");
        Assert.True(verifyThreadsIdx >= 0);
        Assert.Equal("16", verifyArgs[verifyThreadsIdx + 1]);
    }

    private static string F(double n) => n.ToString(CultureInfo.InvariantCulture);
    private sealed class FakeTrash : IClipTrashService
    {
        public bool Fail { get; set; }
        public Task MoveToTrashAsync(string fullPath, CancellationToken cancellationToken = default)
        {
            if (Fail) throw new InvalidOperationException("Test trash failure");
            File.Move(fullPath, fullPath + ".trashed");
            return Task.CompletedTask;
        }
    }
    private sealed class Settings(AppSettings value) : IAppSettingsStore
    {
        public Task<AppSettings> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(value);
        public Task SaveAsync(AppSettings settings, CancellationToken cancellationToken = default) => throw new NotImplementedException();
    }
}
