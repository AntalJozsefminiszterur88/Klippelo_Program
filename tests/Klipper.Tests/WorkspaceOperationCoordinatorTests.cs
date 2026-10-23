using Klipper.Web.Api.Services;

namespace Klipper.Tests;

public sealed class WorkspaceOperationCoordinatorTests
{
    [Fact]
    public void RejectsOverlappingOperationsAndAllowsRestartAfterCleanup()
    {
        using var coordinator = new WorkspaceOperationCoordinator();
        var first = coordinator.Begin();
        Assert.Throws<WorkspaceBusyException>(() => coordinator.Begin());
        first.Dispose();
        first.Dispose();
        using var next = coordinator.Begin();
        Assert.Throws<WorkspaceBusyException>(() => coordinator.Begin());
    }
}
