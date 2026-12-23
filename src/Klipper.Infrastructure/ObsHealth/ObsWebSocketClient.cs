using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Klipper.Infrastructure.ObsHealth;

public static class ObsWebSocketClient
{
    public static async Task<ObsWsState?> QueryAsync(string? obsConfigDir, CancellationToken cancellationToken = default)
    {
        var config = ObsAudioHealthEvaluator.TryReadObsWebSocketConfig(obsConfigDir);
        if (config is null || !config.Value.Enabled)
        {
            return null;
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
        var ct = timeoutCts.Token;

        using var ws = new ClientWebSocket();
        try
        {
            await ws.ConnectAsync(new Uri($"ws://127.0.0.1:{config.Value.Port}"), ct);

            using var helloDoc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct));
            if (helloDoc.RootElement.GetProperty("op").GetInt32() != 0)
            {
                return null;
            }

            string? authToken = null;
            var helloData = helloDoc.RootElement.GetProperty("d");
            if (helloData.TryGetProperty("authentication", out var authProp))
            {
                var salt = authProp.GetProperty("salt").GetString() ?? string.Empty;
                var challenge = authProp.GetProperty("challenge").GetString() ?? string.Empty;
                var secret = Sha256Base64(config.Value.Password + salt);
                authToken = Sha256Base64(secret + challenge);
            }

            var identifyPayload = new Dictionary<string, object>
            {
                ["rpcVersion"] = 1,
                ["eventSubscriptions"] = 0,
            };
            if (!string.IsNullOrEmpty(authToken))
            {
                identifyPayload["authentication"] = authToken;
            }

            await SendJsonAsync(ws, new { op = 1, d = identifyPayload }, ct);

            using var identifiedDoc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct));
            if (identifiedDoc.RootElement.GetProperty("op").GetInt32() != 2)
            {
                return null;
            }

            var seq = 0;

            async Task<JsonElement?> RequestAsync(string requestType, object? requestData = null)
            {
                seq++;
                var reqId = seq.ToString();
                var data = requestData is null
                    ? (object)new { requestType, requestId = reqId }
                    : new { requestType, requestId = reqId, requestData };

                await SendJsonAsync(ws, new { op = 6, d = data }, ct);

                while (true)
                {
                    using var doc = JsonDocument.Parse(await ReceiveTextAsync(ws, ct));
                    if (doc.RootElement.GetProperty("op").GetInt32() != 7)
                    {
                        continue;
                    }

                    var d = doc.RootElement.GetProperty("d");
                    if (!string.Equals(d.GetProperty("requestId").GetString(), reqId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var ok = d.TryGetProperty("requestStatus", out var status)
                        && status.TryGetProperty("result", out var resultProp)
                        && resultProp.GetBoolean();
                    if (!ok || !d.TryGetProperty("responseData", out var responseData))
                    {
                        return null;
                    }

                    return responseData.Clone();
                }
            }

            async Task<ObsInputState?> FetchInputAsync(string? name)
            {
                if (string.IsNullOrWhiteSpace(name))
                {
                    return null;
                }

                var deviceId = string.Empty;
                var muted = false;
                var volumeMul = 1.0;
                var tracks = new Dictionary<int, bool>();

                var settingsResp = await RequestAsync("GetInputSettings", new { inputName = name });
                if (settingsResp is { } s && s.TryGetProperty("inputSettings", out var inputSettings)
                    && inputSettings.TryGetProperty("device_id", out var devProp))
                {
                    deviceId = devProp.GetString() ?? string.Empty;
                }

                var muteResp = await RequestAsync("GetInputMute", new { inputName = name });
                if (muteResp is { } m && m.TryGetProperty("inputMuted", out var muteProp))
                {
                    muted = muteProp.GetBoolean();
                }

                var volResp = await RequestAsync("GetInputVolume", new { inputName = name });
                if (volResp is { } v && v.TryGetProperty("inputVolumeMul", out var volProp))
                {
                    volumeMul = volProp.GetDouble();
                }

                var tracksResp = await RequestAsync("GetInputAudioTracks", new { inputName = name });
                if (tracksResp is { } t && t.TryGetProperty("inputAudioTracks", out var trProp))
                {
                    foreach (var prop in trProp.EnumerateObject())
                    {
                        if (int.TryParse(prop.Name, out var trackNum))
                        {
                            tracks[trackNum] = prop.Value.GetBoolean();
                        }
                    }
                }

                return new ObsInputState(name, deviceId, muted, volumeMul, tracks);
            }

            var replayActive = true;
            var rbResp = await RequestAsync("GetReplayBufferStatus");
            if (rbResp is { } rb && rb.TryGetProperty("outputActive", out var activeProp))
            {
                replayActive = activeProp.GetBoolean();
            }

            string? desktopName = null;
            string? micName = null;
            var specialResp = await RequestAsync("GetSpecialInputs");
            if (specialResp is { } sp)
            {
                if (sp.TryGetProperty("desktop1", out var dProp) && dProp.ValueKind == JsonValueKind.String)
                {
                    desktopName = dProp.GetString();
                }

                if (sp.TryGetProperty("mic1", out var mProp) && mProp.ValueKind == JsonValueKind.String)
                {
                    micName = mProp.GetString();
                }
            }

            var desktop = await FetchInputAsync(desktopName);
            var mic = await FetchInputAsync(micName);
            return new ObsWsState(replayActive, desktop, mic);
        }
        catch
        {
            return null;
        }
        finally
        {
            if (ws.State == WebSocketState.Open)
            {
                try
                {
                    using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", closeCts.Token);
                }
                catch
                {
                }
            }
        }
    }

    private static string Sha256Base64(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToBase64String(bytes);
    }

    private static async Task SendJsonAsync(ClientWebSocket ws, object payload, CancellationToken ct)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload);
        await ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct);
    }

    private static async Task<string> ReceiveTextAsync(ClientWebSocket ws, CancellationToken ct)
    {
        var buffer = new byte[8192];
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await ws.ReceiveAsync(buffer, ct);
            if (result.MessageType == WebSocketMessageType.Close)
            {
                throw new WebSocketException("WebSocket closed by OBS.");
            }

            ms.Write(buffer, 0, result.Count);
            if (result.EndOfMessage)
            {
                return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
    }
}
