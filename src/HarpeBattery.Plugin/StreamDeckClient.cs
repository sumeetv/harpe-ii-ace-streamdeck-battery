using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using HarpeBattery.Core;

namespace HarpeBattery.Plugin;

internal sealed class StreamDeckClient : IDisposable
{
    private readonly int _port;
    private readonly string _pluginUuid;
    private readonly string _registerEvent;
    private readonly BatteryMonitorService _monitor;
    private readonly Action<string> _log;

    private readonly ClientWebSocket _ws = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private readonly ConcurrentDictionary<string, PluginSettings> _contexts = new();

    private CancellationTokenSource? _cts;

    public StreamDeckClient(
        int port,
        string pluginUuid,
        string registerEvent,
        BatteryMonitorService monitor,
        Action<string> log)
    {
        _port = port;
        _pluginUuid = pluginUuid;
        _registerEvent = registerEvent;
        _monitor = monitor;
        _log = log;

        _monitor.SnapshotUpdated += OnBatterySnapshotUpdated;
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        _cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var uri = new Uri($"ws://127.0.0.1:{_port}");

        _log($"Connecting to Stream Deck WebSocket at {uri}...");
        await _ws.ConnectAsync(uri, _cts.Token).ConfigureAwait(false);

        await SendJsonAsync(new
        {
            @event = _registerEvent,
            uuid = _pluginUuid
        }, _cts.Token).ConfigureAwait(false);

        _log($"Registered plugin UUID '{_pluginUuid}' with event '{_registerEvent}'.");

        var buffer = new byte[16 * 1024];
        using var messageStream = new MemoryStream();

        while (_ws.State == WebSocketState.Open && !_cts.IsCancellationRequested)
        {
            messageStream.SetLength(0);
            WebSocketReceiveResult result;
            do
            {
                result = await _ws.ReceiveAsync(buffer, _cts.Token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    _log("Stream Deck closed the WebSocket connection.");
                    return;
                }

                messageStream.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            if (result.MessageType == WebSocketMessageType.Text)
            {
                string json = Encoding.UTF8.GetString(messageStream.GetBuffer(), 0, (int)messageStream.Length);
                await HandleIncomingMessageAsync(json, _cts.Token).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleIncomingMessageAsync(string json, CancellationToken cancellationToken)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            if (!root.TryGetProperty("event", out var eventProp))
            {
                return;
            }

            string eventName = eventProp.GetString() ?? "";
            string? context = root.TryGetProperty("context", out var ctxProp) ? ctxProp.GetString() : null;

            switch (eventName)
            {
                case "willAppear":
                {
                    if (context is not null)
                    {
                        var settings = ExtractSettings(root);
                        _contexts[context] = settings;
                        SyncMonitorInterval();
                        await RenderContextAsync(context, _monitor.LatestSnapshot, settings, cancellationToken).ConfigureAwait(false);
                    }

                    break;
                }

                case "willDisappear":
                {
                    if (context is not null)
                    {
                        _contexts.TryRemove(context, out _);
                        SyncMonitorInterval();
                    }

                    break;
                }

                case "didReceiveSettings":
                {
                    if (context is not null)
                    {
                        var settings = ExtractSettings(root);
                        _contexts[context] = settings;
                        SyncMonitorInterval();
                        await RenderContextAsync(context, _monitor.LatestSnapshot, settings, cancellationToken).ConfigureAwait(false);
                    }

                    break;
                }

                case "keyDown":
                {
                    if (context is not null)
                    {
                        _log("Manual refresh requested via Stream Deck key press.");
                        await _monitor.RequestRefreshAsync("streamdeck-keydown", cancellationToken).ConfigureAwait(false);
                        await SendShowOkAsync(context, cancellationToken).ConfigureAwait(false);
                    }

                    break;
                }

                case "sendToPlugin":
                {
                    if (root.TryGetProperty("payload", out var payload) &&
                        payload.ValueKind == JsonValueKind.Object &&
                        payload.TryGetProperty("command", out var cmdProp) &&
                        string.Equals(cmdProp.GetString(), "refresh", StringComparison.OrdinalIgnoreCase))
                    {
                        _log("Manual refresh requested via Property Inspector.");
                        await _monitor.RequestRefreshAsync("property-inspector", cancellationToken).ConfigureAwait(false);
                    }

                    break;
                }

                case "systemDidWakeUp":
                {
                    _log("Stream Deck event: systemDidWakeUp.");
                    _ = _monitor.ResumeAsync();
                    break;
                }
            }
        }
        catch (Exception ex)
        {
            _log($"Error processing Stream Deck message: {ex.Message}");
        }
    }

    private void OnBatterySnapshotUpdated(BatterySnapshot snapshot)
    {
        if (_ws.State != WebSocketState.Open || _cts is null || _cts.IsCancellationRequested)
        {
            return;
        }

        _ = RenderAllContextsAsync(snapshot, _cts.Token);
    }

    private async Task RenderAllContextsAsync(BatterySnapshot snapshot, CancellationToken cancellationToken)
    {
        foreach (var pair in _contexts)
        {
            await RenderContextAsync(pair.Key, snapshot, pair.Value, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task RenderContextAsync(
        string context,
        BatterySnapshot snapshot,
        PluginSettings settings,
        CancellationToken cancellationToken)
    {
        string imageDataUri = BatterySvgRenderer.RenderDataUri(snapshot, settings);

        await SendJsonAsync(new
        {
            @event = "setTitle",
            context,
            payload = new
            {
                title = "",
                target = 0
            }
        }, cancellationToken).ConfigureAwait(false);

        await SendJsonAsync(new
        {
            @event = "setImage",
            context,
            payload = new
            {
                image = imageDataUri,
                target = 0
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    private Task SendShowOkAsync(string context, CancellationToken cancellationToken) =>
        SendJsonAsync(new
        {
            @event = "showOk",
            context
        }, cancellationToken);

    private void SyncMonitorInterval()
    {
        int minutes = _contexts.IsEmpty
            ? 5
            : _contexts.Values.Min(s => s.PollIntervalMinutes);

        _monitor.UpdatePollInterval(TimeSpan.FromMinutes(minutes));
    }

    private static PluginSettings ExtractSettings(JsonElement root)
    {
        if (root.TryGetProperty("payload", out var payload) &&
            payload.TryGetProperty("settings", out var settingsEl) &&
            settingsEl.ValueKind == JsonValueKind.Object)
        {
            var parsed = JsonSerializer.Deserialize<PluginSettings>(settingsEl.GetRawText());
            if (parsed is not null)
            {
                return parsed.Normalized();
            }
        }

        return new PluginSettings().Normalized();
    }

    private async Task SendJsonAsync(object payload, CancellationToken cancellationToken)
    {
        if (_ws.State != WebSocketState.Open)
        {
            return;
        }

        byte[] bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payload));
        await _sendLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_ws.State == WebSocketState.Open)
            {
                await _ws.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            _sendLock.Release();
        }
    }

    public void Dispose()
    {
        _monitor.SnapshotUpdated -= OnBatterySnapshotUpdated;
        _cts?.Cancel();
        _cts?.Dispose();
        _ws.Dispose();
        _sendLock.Dispose();
    }
}
