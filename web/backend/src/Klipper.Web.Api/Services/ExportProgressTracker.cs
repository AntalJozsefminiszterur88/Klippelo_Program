using Klipper.Core.Models;
using Klipper.Web.Api.Contracts;

namespace Klipper.Web.Api.Services;

public sealed class ExportProgressTracker : IProgress<ClipExportProgress>
{
    private readonly object gate = new();
    private ExportProgressDto current = Idle();

    public ExportProgressDto Current
    {
        get { lock (gate) return current; }
    }

    public void Begin()
    {
        var now = DateTimeOffset.UtcNow;
        lock (gate)
        {
            current = new ExportProgressDto(
                true, "preparing", "A művelet indítása…", 0, 0, 0, now, now);
        }
    }

    public void Report(ClipExportProgress value)
    {
        lock (gate)
        {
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
        }
    }

    private static ExportProgressDto Idle()
    {
        var now = DateTimeOffset.UtcNow;
        return new ExportProgressDto(false, "idle", "Nincs folyamatban renderelés.", 0, 0, 0, null, now);
    }
}
