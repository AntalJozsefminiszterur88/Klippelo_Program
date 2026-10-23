namespace Klipper.Web.Api.Services;

// Export, trimming and file changes must share one gate. Presence counting alone
// cannot atomically reject two simultaneous starts.
public sealed class WorkspaceOperationCoordinator : IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);

    public IDisposable Begin()
    {
        if (!gate.Wait(0))
            throw new WorkspaceBusyException();
        return new Registration(gate);
    }

    public void Dispose() => gate.Dispose();

    private sealed class Registration(SemaphoreSlim gate) : IDisposable
    {
        private SemaphoreSlim? owner = gate;
        public void Dispose() => Interlocked.Exchange(ref owner, null)?.Release();
    }
}

public sealed class WorkspaceBusyException() : InvalidOperationException(
    "Másik export, vágás vagy fájlművelet még folyamatban van. Várd meg a befejezését, vagy állítsd le az exportot.");
