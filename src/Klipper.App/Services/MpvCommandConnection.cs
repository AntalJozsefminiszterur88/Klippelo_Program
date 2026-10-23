using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Klipper.App.Services;

internal sealed class MpvCommandConnection : IDisposable
{
    private readonly Stream commandStream;
    private readonly StreamWriter commandWriter;
    private readonly StreamReader commandReader;
    private long nextRequestId;

    private MpvCommandConnection(Stream stream)
    {
        commandStream = stream;
        commandWriter = new StreamWriter(stream, new UTF8Encoding(false), 1024, leaveOpen: true)
        {
            NewLine = "\n", AutoFlush = true,
        };
        commandReader = new StreamReader(stream, Encoding.UTF8, false, 1024, leaveOpen: true);
    }

    public static async Task<MpvCommandConnection> ConnectAsync(string endpoint, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        while (!timeout.IsCancellationRequested)
        {
            try
            {
                if (OperatingSystem.IsWindows() || File.Exists(endpoint))
                    return new MpvCommandConnection(await MpvIpcTransport.ConnectAsync(endpoint, timeout.Token));
            }
            catch (Exception) when (!timeout.IsCancellationRequested) { }
            await Task.Delay(100, timeout.Token);
        }
        throw new TimeoutException("Az mpv preview nem allt keszre idoben.");
    }

    public async Task SendAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false)
    {
        var response = await SendCommandInternalLockedAsync(command, cancellationToken, isAsync);
        if (!string.Equals(response.Error, "success", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(response.Error);
        }
    }

    public async Task TrySendAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false)
    {
        _ = await SendCommandInternalLockedAsync(command, cancellationToken, isAsync);
    }

    private async Task<MpvResponse> SendCommandInternalLockedAsync(object[] command, CancellationToken cancellationToken, bool isAsync = false)
    {
        if (!commandStream.CanRead || !commandStream.CanWrite)
        {
            throw new InvalidOperationException("Az mpv IPC nincs inicializálva vagy a kapcsolat megszűnt.");
        }

        var requestId = Interlocked.Increment(ref nextRequestId);
        var requestObj = isAsync
            ? (object)new { command, request_id = requestId, async = true }
            : (object)new { command, request_id = requestId };
        var payload = JsonSerializer.Serialize(requestObj);

        System.IO.File.AppendAllText("/tmp/klipper_ipc.log", $"[IPC SEND] {payload}\n");
        await commandWriter.WriteLineAsync(payload.AsMemory(), cancellationToken);

        while (true)
        {
            var responseLine = await commandReader.ReadLineAsync(cancellationToken)
                ?? throw new InvalidOperationException("Az mpv nem adott valaszt az IPC parancsra.");

            System.IO.File.AppendAllText("/tmp/klipper_ipc.log", $"[IPC RECV] {responseLine}\n");

            var response = JsonSerializer.Deserialize<MpvResponse>(responseLine)
                ?? throw new InvalidOperationException("Az mpv válaszát nem sikerült feldolgozni.");

            if (response.RequestId == requestId && response.Error is not null)
            {
                return response;
            }
        }
    }

    public void Dispose()
    {
        try { commandWriter.Dispose(); }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        finally
        {
            commandReader.Dispose();
            commandStream.Dispose();
        }
    }

    private sealed record MpvResponse(
        [property: JsonPropertyName("error")] string? Error,
        [property: JsonPropertyName("data")] JsonElement Data,
        [property: JsonPropertyName("request_id")] long? RequestId);
}
