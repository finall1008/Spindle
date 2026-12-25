using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Spindle.Core.Library;
using Spindle.Core.Settings;

namespace Spindle.Core.Network;

/// <summary>
/// Emby WebSocket 实时同步 + 定时周期同步
/// </summary>
public sealed class SyncScheduler : IDisposable
{
    private static readonly byte[] SessionsStartPayload =
        Encoding.UTF8.GetBytes("""{"MessageType":"SessionsStart","Data":"0,1500"}""");

    private static readonly byte[] KeepAlivePayload =
        Encoding.UTF8.GetBytes("""{"MessageType":"KeepAlive"}""");

    private readonly EmbyClient _client;
    private readonly LibraryRepository _library;
    private readonly SettingsStore _settings;
    private readonly Lock _lock = new();

    private ClientWebSocket? _ws;
    private CancellationTokenSource? _wsCts;
    private CancellationTokenSource? _reconnectCts;
    private CancellationTokenSource? _periodicCts;
    private bool _active;
    private bool _disposed;

    public SyncScheduler(EmbyClient client, LibraryRepository library, SettingsStore settings)
    {
        _client = client;
        _library = library;
        _settings = settings;
    }

    public void Start()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _active = true;
        }
        if (_client.Session is null) return;
        _library.RequestSync(delayMs: 300);
        ConnectWebSocket();
        SchedulePeriodic();
    }

    public void Stop()
    {
        CancellationTokenSource? periodicCts;
        lock (_lock)
        {
            _active = false;
            periodicCts = _periodicCts;
            _periodicCts = null;
        }
        DisconnectWebSocket();
        periodicCts?.Cancel();
        periodicCts?.Dispose();
    }

    public void SchedulePeriodic()
    {
        CancellationTokenSource? oldCts;
        CancellationTokenSource? newCts = null;
        TimeSpan duration;

        lock (_lock)
        {
            oldCts = _periodicCts;
            _periodicCts = null;
            duration = _settings.SyncInterval.Duration();
            if (_active && !_disposed && duration > TimeSpan.Zero && _client.Session is not null)
            {
                newCts = new CancellationTokenSource();
                _periodicCts = newCts;
            }
        }

        oldCts?.Cancel();
        oldCts?.Dispose();

        if (newCts is null) return;
        var token = newCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                while (!token.IsCancellationRequested)
                {
                    await Task.Delay(duration, token).ConfigureAwait(false);
                    if (token.IsCancellationRequested || !IsActive()) break;
                    _ = await _library.SyncAsync(ct: token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Stopped or rescheduled
            }
        }, CancellationToken.None);
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            _active = false;
        }
        Stop();
    }

    private bool IsActive()
    {
        lock (_lock)
        {
            return _active && !_disposed;
        }
    }

    private void DisconnectWebSocket()
    {
        ClientWebSocket? ws;
        CancellationTokenSource? wsCts;
        CancellationTokenSource? reconnectCts;

        lock (_lock)
        {
            ws = _ws;
            _ws = null;
            wsCts = _wsCts;
            _wsCts = null;
            reconnectCts = _reconnectCts;
            _reconnectCts = null;
        }

        reconnectCts?.Cancel();
        reconnectCts?.Dispose();
        wsCts?.Cancel();
        wsCts?.Dispose();

        if (ws is not null)
        {
            try
            {
                ws.Abort();
            }
            catch
            {
                // Ignore abort errors
            }
            finally
            {
                ws.Dispose();
            }
        }
    }

    private void ConnectWebSocket()
    {
        ClientWebSocket ws;
        CancellationTokenSource wsCts;
        Uri? url;

        lock (_lock)
        {
            if (!_active || _disposed || _ws is not null) return;
            url = _client.WebSocketUrl();
            if (url is null) return;
            ws = new ClientWebSocket();
            wsCts = new CancellationTokenSource();
            _ws = ws;
            _wsCts = wsCts;
        }

        var token = wsCts.Token;
        _ = Task.Run(() => RunWebSocketAsync(ws, url, token), CancellationToken.None);
    }

    private async Task RunWebSocketAsync(ClientWebSocket ws, Uri url, CancellationToken ct)
    {
        using var sendLock = new SemaphoreSlim(1, 1);
        using var keepAliveCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? keepAliveTask = null;

        try
        {
            await ws.ConnectAsync(url, ct).ConfigureAwait(false);
            await SendTextAsync(ws, SessionsStartPayload, sendLock, ct).ConfigureAwait(false);

            keepAliveTask = Task.Run(async () =>
            {
                try
                {
                    while (!keepAliveCts.Token.IsCancellationRequested)
                    {
                        await Task.Delay(TimeSpan.FromSeconds(30), keepAliveCts.Token).ConfigureAwait(false);
                        if (keepAliveCts.Token.IsCancellationRequested || ws.State != WebSocketState.Open) break;
                        await SendTextAsync(ws, KeepAlivePayload, sendLock, keepAliveCts.Token).ConfigureAwait(false);
                    }
                }
                catch
                {
                    // Handled by receive loop
                }
            }, CancellationToken.None);

            var buffer = new byte[4096];
            using var ms = new MemoryStream();

            while (!ct.IsCancellationRequested && ws.State == WebSocketState.Open)
            {
                ms.SetLength(0);
                WebSocketReceiveResult result;
                do
                {
                    result = await ws.ReceiveAsync(buffer, ct).ConfigureAwait(false);
                    if (result.MessageType == WebSocketMessageType.Close)
                    {
                        return;
                    }
                    if (result.Count > 0)
                    {
                        ms.Write(buffer, 0, result.Count);
                    }
                }
                while (!result.EndOfMessage);

                if (result.MessageType == WebSocketMessageType.Text && ms.Length > 0)
                {
                    HandleMessage(ms.GetBuffer().AsSpan(0, (int)ms.Length));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            // Fall through to reconnect
        }
        finally
        {
            keepAliveCts.Cancel();
            if (keepAliveTask is not null)
            {
                try
                {
                    await keepAliveTask.ConfigureAwait(false);
                }
                catch
                {
                    // Ignore keepalive teardown errors
                }
            }

            bool shouldReconnect = false;
            lock (_lock)
            {
                if (ReferenceEquals(_ws, ws))
                {
                    _ws = null;
                    _wsCts?.Dispose();
                    _wsCts = null;
                    shouldReconnect = _active && !_disposed;
                }
            }
            ws.Dispose();

            if (shouldReconnect)
            {
                ScheduleReconnect();
            }
        }
    }

    private static async Task SendTextAsync(
        ClientWebSocket ws,
        byte[] payload,
        SemaphoreSlim sendLock,
        CancellationToken ct)
    {
        await sendLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (ws.State == WebSocketState.Open)
            {
                await ws.SendAsync(payload, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            sendLock.Release();
        }
    }

    private void HandleMessage(ReadOnlySpan<byte> utf8)
    {
        try
        {
            using var doc = JsonDocument.Parse(utf8.ToArray());
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("MessageType", out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                var type = prop.GetString();
                if (type is "LibraryChanged" or "UserDataChanged")
                {
                    _library.RequestSync(delayMs: 2500);
                }
            }
        }
        catch
        {
            // Ignore malformed messages
        }
    }

    private void ScheduleReconnect()
    {
        CancellationTokenSource? oldCts;
        CancellationTokenSource? newCts = null;

        lock (_lock)
        {
            oldCts = _reconnectCts;
            _reconnectCts = null;
            if (_active && !_disposed)
            {
                newCts = new CancellationTokenSource();
                _reconnectCts = newCts;
            }
        }

        oldCts?.Cancel();
        oldCts?.Dispose();

        if (newCts is null) return;
        var token = newCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), token).ConfigureAwait(false);
                if (!token.IsCancellationRequested && IsActive())
                {
                    ConnectWebSocket();
                }
            }
            catch (OperationCanceledException)
            {
                // Cancelled
            }
        }, CancellationToken.None);
    }
}
