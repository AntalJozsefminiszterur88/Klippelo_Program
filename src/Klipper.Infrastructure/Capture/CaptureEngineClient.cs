using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Klipper.Infrastructure.Capture;

/// <summary>
/// Egy futó klipper-capture folyamat. Soronként egy JSON objektummal beszélünk
/// vele: parancs megy a stdin-re, válasz ("reply") és esemény jön a stdout-on,
/// a stderr ember által olvasható napló. A folyamat magától kilép, ha a stdin
/// bezárul, így a backend halála után sem marad árva rögzítő.
/// </summary>
public sealed class CaptureEngineClient : IAsyncDisposable
{
    public const int ProtocolVersion = 1;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Process process;
    private readonly StreamWriter stdin;
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> pending = new();
    private readonly Queue<string> stderrTail = new();
    private readonly Task stdoutPump;
    private readonly Task stderrPump;
    private long nextId;
    private int disposed;

    private CaptureEngineClient(Process process)
    {
        this.process = process;
        stdin = new StreamWriter(process.StandardInput.BaseStream, Utf8NoBom) { AutoFlush = false, NewLine = "\n" };
        stdoutPump = Task.Run(PumpStdoutAsync);
        stderrPump = Task.Run(PumpStderrAsync);
    }

    /// <summary>Esemény a motortól (status, replay_saved, save_failed, log, warning...).</summary>
    public event Action<string, JsonElement>? EventReceived;

    /// <summary>A folyamat kilépett (akár kérésre, akár összeomlás miatt).</summary>
    public event Action? Exited;

    public string ExecutablePath { get; private init; } = string.Empty;

    public bool HasExited
    {
        get
        {
            try
            {
                return process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }

    public string GetStderrTail()
    {
        lock (stderrTail)
        {
            return string.Join('\n', stderrTail);
        }
    }

    public static CaptureEngineClient Start(string executablePath)
    {
        var startInfo = new ProcessStartInfo(executablePath)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
            WorkingDirectory = Path.GetDirectoryName(executablePath) ?? string.Empty,
        };

        try
        {
            var process = Process.Start(startInfo)
                ?? throw new CaptureEngineException("A beépített rögzítő folyamata nem indult el.");
            return new CaptureEngineClient(process) { ExecutablePath = executablePath };
        }
        catch (Win32Exception error)
        {
            throw new CaptureEngineException($"A beépített rögzítő nem indítható: {error.Message}");
        }
    }

    /// <summary>
    /// Parancsot küld és megvárja a választ. Sikertelen válasznál
    /// <see cref="CaptureEngineException"/>-t dob a motor hibaüzenetével.
    /// </summary>
    public async Task<JsonElement> SendAsync(
        string command,
        JsonObject? arguments = null,
        TimeSpan? timeout = null,
        CancellationToken cancellationToken = default)
    {
        if (HasExited)
        {
            throw new CaptureEngineException("A beépített rögzítő nem fut.");
        }

        var id = Interlocked.Increment(ref nextId);
        var message = arguments is null ? new JsonObject() : (JsonObject)arguments.DeepClone();
        message["cmd"] = command;
        message["id"] = id;

        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        pending[id] = completion;

        try
        {
            await writeGate.WaitAsync(cancellationToken);
            try
            {
                await stdin.WriteLineAsync(message.ToJsonString().AsMemory(), cancellationToken);
                await stdin.FlushAsync(cancellationToken);
            }
            catch (Exception error) when (error is IOException or ObjectDisposedException)
            {
                throw new CaptureEngineException("A beépített rögzítő nem fogad parancsot (kilépett).");
            }
            finally
            {
                writeGate.Release();
            }

            using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutSource.CancelAfter(timeout ?? TimeSpan.FromSeconds(10));
            JsonElement reply;
            try
            {
                reply = await completion.Task.WaitAsync(timeoutSource.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new CaptureEngineException($"A beépített rögzítő nem válaszolt időben ({command}).");
            }

            if (reply.TryGetProperty("ok", out var ok) && ok.ValueKind == JsonValueKind.True)
            {
                return reply;
            }

            var errorText = reply.TryGetProperty("error", out var errorProperty)
                ? errorProperty.GetString()
                : null;
            throw new CaptureEngineException(errorText ?? $"A beépített rögzítő hibát jelzett ({command}).");
        }
        finally
        {
            pending.TryRemove(id, out _);
        }
    }

    private async Task PumpStdoutAsync()
    {
        try
        {
            while (await process.StandardOutput.ReadLineAsync() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                JsonElement root;
                try
                {
                    using var document = JsonDocument.Parse(line);
                    root = document.RootElement.Clone();
                }
                catch (JsonException)
                {
                    continue; // nem protokoll sor (pl. egy könyvtár kiírása)
                }

                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty("event", out var eventProperty) ||
                    eventProperty.ValueKind != JsonValueKind.String)
                {
                    continue;
                }

                var name = eventProperty.GetString() ?? string.Empty;
                if (name == "reply")
                {
                    if (root.TryGetProperty("id", out var idProperty) &&
                        idProperty.TryGetInt64(out var id) &&
                        pending.TryRemove(id, out var completion))
                    {
                        completion.TrySetResult(root);
                    }

                    continue;
                }

                try
                {
                    EventReceived?.Invoke(name, root);
                }
                catch
                {
                    // Egy hibás feliratkozó nem állíthatja meg az olvasást.
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
        finally
        {
            foreach (var entry in pending)
            {
                entry.Value.TrySetException(new CaptureEngineException("A beépített rögzítő váratlanul kilépett."));
            }

            try
            {
                Exited?.Invoke();
            }
            catch
            {
            }
        }
    }

    private async Task PumpStderrAsync()
    {
        try
        {
            while (await process.StandardError.ReadLineAsync() is { } line)
            {
                lock (stderrTail)
                {
                    stderrTail.Enqueue(line);
                    while (stderrTail.Count > 40)
                    {
                        stderrTail.Dequeue();
                    }
                }
            }
        }
        catch (Exception error) when (error is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0)
        {
            return;
        }

        try
        {
            if (!HasExited)
            {
                // Udvarias leállítás: a "quit" lezárja a folyamatban lévő mentéseket is.
                try
                {
                    await SendAsync("quit", timeout: TimeSpan.FromSeconds(5));
                }
                catch
                {
                }

                try
                {
                    stdin.Close();
                }
                catch
                {
                }

                using var exitTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                try
                {
                    await process.WaitForExitAsync(exitTimeout.Token);
                }
                catch (OperationCanceledException)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                    }
                }
            }

            await Task.WhenAny(Task.WhenAll(stdoutPump, stderrPump), Task.Delay(TimeSpan.FromSeconds(2)));
        }
        finally
        {
            process.Dispose();
            writeGate.Dispose();
        }
    }
}
