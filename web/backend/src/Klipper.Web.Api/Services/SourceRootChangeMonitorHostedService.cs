namespace Klipper.Web.Api.Services;

public sealed class SourceRootChangeMonitorHostedService(SourceRootChangeMonitor changeMonitor) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        return changeMonitor.InitializeAsync(cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }
}
