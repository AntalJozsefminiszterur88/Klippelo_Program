using Klipper.Core.Models;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class ExportProgressTrackerTests
{
    [Fact]
    public void StopCancelsActiveTokenAndKeepsProgressUntilCleanupFinishes()
    {
        var tracker = new ExportProgressTracker();
        var token = tracker.Begin();
        tracker.Report(new ClipExportProgress("uploading", "upload", 63, 2, 7));
        tracker.Cancel();
        Assert.True(token.IsCancellationRequested);
        Assert.True(tracker.Current.IsRunning);
        Assert.Equal("cancelling", tracker.Current.Phase);
        tracker.Report(new ClipExportProgress("uploading", "late", 64, 2, 7));
        Assert.Equal("cancelling", tracker.Current.Phase);
        tracker.FinishCancelled();
        Assert.False(tracker.Current.IsRunning);
        Assert.Equal("cancelled", tracker.Current.Phase);
        Assert.Equal(63, tracker.Current.Percent);
        tracker.Report(new ClipExportProgress("uploading", "late", 65, 2, 7));
        Assert.False(tracker.Current.IsRunning);
        Assert.False(tracker.Begin().IsCancellationRequested);
        tracker.Finish(true);
    }

    [Fact]
    public void ConcurrentStartDoesNotReplaceActiveCancellationToken()
    {
        var tracker = new ExportProgressTracker();
        var token = tracker.Begin();
        Assert.Throws<InvalidOperationException>(() => tracker.Begin());
        tracker.Cancel();
        Assert.True(token.IsCancellationRequested);
        tracker.FinishCancelled();
    }

    [Fact]
    public void ApplicationShutdownCancelsOperation()
    {
        var tracker = new ExportProgressTracker();
        using var lifetime = new CancellationTokenSource();
        var token = tracker.Begin(lifetime.Token);
        lifetime.Cancel();
        Assert.True(token.IsCancellationRequested);
        tracker.FinishCancelled();
    }

    [Fact]
    public void ReportPublishesCurrentOperationState()
    {
        var tracker = new ExportProgressTracker();

        tracker.Begin();
        tracker.Report(new ClipExportProgress("uploading", "2/7 – feltöltés", 63, 2, 7));

        var state = tracker.Current;
        Assert.True(state.IsRunning);
        Assert.Equal("uploading", state.Phase);
        Assert.Equal("2/7 – feltöltés", state.Message);
        Assert.Equal(63, state.Percent);
        Assert.Equal(2, state.Completed);
        Assert.Equal(7, state.Total);
    }

    [Fact]
    public void FinishMarksOperationAsCompleted()
    {
        var tracker = new ExportProgressTracker();
        tracker.Begin();

        tracker.Finish(succeeded: true);

        Assert.False(tracker.Current.IsRunning);
        Assert.Equal("completed", tracker.Current.Phase);
        Assert.Equal(100, tracker.Current.Percent);
    }
}
