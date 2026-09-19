using Klipper.Core.Models;
using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class ExportProgressTrackerTests
{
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
