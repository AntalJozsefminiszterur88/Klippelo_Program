using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class ClientPresenceTrackerTests
{
    [Fact]
    public void OperationRegistrationIsCountedAndReleasedExactlyOnce()
    {
        var tracker = new ClientPresenceTracker();
        var operation = tracker.TrackOperation();

        Assert.Equal(1, tracker.ActiveOperations);

        operation.Dispose();
        operation.Dispose();

        Assert.Equal(0, tracker.ActiveOperations);
    }

    [Fact]
    public void ClientAndOperationAreTrackedIndependently()
    {
        var tracker = new ClientPresenceTracker();
        using var client = tracker.Track();
        using var operation = tracker.TrackOperation();

        Assert.Equal(1, tracker.ActiveClients);
        Assert.Equal(1, tracker.ActiveOperations);
    }
}
