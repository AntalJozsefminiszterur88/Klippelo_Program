using System.Text;
using System.Text.Json;

namespace Klipper.App.Services;

internal sealed class MpvPlaybackObserver(Action<string?, JsonElement> onPropertyChanged) : IDisposable
{
    private Stream? observationStream;
    private CancellationTokenSource? observationCts;
    private Task? observationTask;
    private long nextRequestId;

    public async Task StartAsync(string endpoint, CancellationToken cancellationToken)
    {
        await StopAsync();

        observationCts = new CancellationTokenSource();
        var observationToken = observationCts.Token;

        observationTask = Task.Run(
            () => ObservePlaybackAsync(endpoint, observationToken),
            cancellationToken);
    }

    public async Task StopAsync()
    {
        var cts = observationCts;
        observationCts = null;

        try
        {
            cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            observationStream?.Dispose();
        }
        catch
        {
        }
        finally
        {
            observationStream = null;
        }

        var task = observationTask;
        observationTask = null;

        if (task is null)
        {
            cts?.Dispose();
            return;
        }

        try
        {
            await task;
        }
        catch
        {
        }
        finally
        {
            cts?.Dispose();
        }
    }

    private async Task ObservePlaybackAsync(string endpoint, CancellationToken cancellationToken)
    {
        try
        {
            await using var stream = await MpvIpcTransport.ConnectAsync(endpoint, cancellationToken);
            observationStream = stream;

            await using var writer = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
            {
                NewLine = "\n",
                AutoFlush = true
            };
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, 1024, leaveOpen: true);

            foreach (var property in new[] { "playlist-pos", "path", "time-pos", "duration", "pause" })
            {
                var request = JsonSerializer.Serialize(new
                {
                    command = new object[] { "observe_property", Interlocked.Increment(ref nextRequestId), property }
                });

                await writer.WriteLineAsync(request.AsMemory(), cancellationToken);
            }

            while (!cancellationToken.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(cancellationToken);
                if (line is null)
                {
                    break;
                }

                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;

                if (!root.TryGetProperty("event", out var eventElement)
                    || !string.Equals(eventElement.GetString(), "property-change", StringComparison.Ordinal))
                {
                    continue;
                }

                if (!root.TryGetProperty("name", out var nameElement))
                {
                    continue;
                }

                var propertyName = nameElement.GetString();
                var hasData = root.TryGetProperty("data", out var dataElement);
                onPropertyChanged(propertyName, hasData ? dataElement : default);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch
        {
        }
        finally
        {
            if (observationStream is not null)
            {
                try
                {
                    observationStream.Dispose();
                }
                catch
                {
                }

                observationStream = null;
            }
        }
    }

    public void Dispose()
    {
        try { observationCts?.Cancel(); } catch (ObjectDisposedException) { }
        observationStream?.Dispose();
    }
}
