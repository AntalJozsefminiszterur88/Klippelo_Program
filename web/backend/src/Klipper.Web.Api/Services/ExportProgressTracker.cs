using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;

namespace Klipper.Web.Api.Services;

public sealed class ExportProgressTracker : IProgress<ClipExportProgress>
{
    private readonly object gate = new();
    private ExportProgressDto current = Idle();
    private CancellationTokenSource? cancellation;

    public ExportProgressDto Current
    {
        get { lock (gate) return current; }
    }

    public CancellationToken Begin(CancellationToken applicationStopping = default)
    {
        var now = DateTimeOffset.UtcNow;
        lock (gate)
        {
            if (current.IsRunning)
                throw new InvalidOperationException("Már folyamatban van egy export.");
            cancellation = CancellationTokenSource.CreateLinkedTokenSource(applicationStopping);
            current = new ExportProgressDto(
                true, "preparing", "A művelet indítása…", 0, 0, 0, now, now);
            return cancellation.Token;
        }
    }

    public void Cancel()
    {
        lock (gate)
        {
            if (!current.IsRunning || cancellation is null) return;
            current = current with { Phase = "cancelling", Message = "A folyamat leállítása…", UpdatedAtUtc = DateTimeOffset.UtcNow };
            cancellation.Cancel();
        }
    }

    public void FinishCancelled()
    {
        lock (gate)
        {
            current = current with
            {
                IsRunning = false, Phase = "cancelled",
                Message = "A folyamat leállítva. A kész exportok megmaradtak, a feltöltés újraindítható.",
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            cancellation?.Dispose();
            cancellation = null;
        }
    }

    public void Report(ClipExportProgress value)
    {
        lock (gate)
        {
            if (!current.IsRunning || cancellation?.IsCancellationRequested == true) return;
            current = current with
            {
                IsRunning = true,
                Phase = value.Phase,
                Message = value.Message,
                Percent = Math.Clamp(value.Percent, 0, 100),
                Completed = value.Completed,
                Total = value.Total,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
        }
    }

    public void Finish(bool succeeded, string? errorMessage = null)
    {
        lock (gate)
        {
            current = current with
            {
                IsRunning = false,
                Phase = succeeded ? "completed" : "failed",
                Message = succeeded ? current.Message : $"Hiba: {errorMessage}",
                Percent = succeeded ? 100 : current.Percent,
                UpdatedAtUtc = DateTimeOffset.UtcNow,
            };
            cancellation?.Dispose();
            cancellation = null;
        }
    }

    private static ExportProgressDto Idle()
    {
        var now = DateTimeOffset.UtcNow;
        return new ExportProgressDto(false, "idle", "Nincs folyamatban renderelés.", 0, 0, 0, null, now);
    }
}
