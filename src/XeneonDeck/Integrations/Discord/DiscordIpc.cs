using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Transportschicht zum Discord-Client: Named Pipe "discord-ipc-N", Rahmen (op, Laenge, JSON),
/// Anfragen mit Nonce und Zuordnung der Antworten. Was die Befehle bedeuten, weiss nur <see cref="DiscordService"/>.
/// </summary>
internal sealed class DiscordIpc
{
    private NamedPipeClientStream? _pipe;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Dictionary<string, TaskCompletionSource<JsonObject>> _pending = new();

    /// <summary>DISPATCH-Ereignis von Discord (evt, data). Kommt auf dem Lese-Thread.</summary>
    public event Action<string, JsonObject?>? Event;

    /// <summary>Die Verbindung ist unerwartet abgebrochen (Lese-Thread).</summary>
    public event Action? Lost;

    public bool IsConnected => _pipe is { IsConnected: true };

    /// <summary>Verbindet sich mit dem ersten erreichbaren Discord-Client und wartet auf READY.</summary>
    public async Task ConnectAsync(string? clientId, CancellationToken ct)
    {
        Close();
        Exception? last = null;
        for (int i = 0; i < 10; i++)
        {
            var p = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await p.ConnectAsync(500, ct);
                _pipe = p;
                break;
            }
            catch (Exception ex) { last = ex; p.Dispose(); }
        }
        if (_pipe == null) throw last as TimeoutException ?? new TimeoutException("Discord läuft nicht");

        var ready = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending) _pending["READY"] = ready;
        var pipe = _pipe;
        _ = Task.Run(() => ReadLoop(pipe));
        await WriteFrame(0, $"{{\"v\":1,\"client_id\":\"{clientId}\"}}");
        var res = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        if (res["evt"]?.GetValue<string>() != "READY")
            throw new InvalidOperationException(ErrorText(res) ?? "Discord lehnt die Verbindung ab (Client ID pruefen).");
    }

    /// <summary>Schliesst die Verbindung; offene Anfragen schlagen fehl.</summary>
    public void Close()
    {
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
        FailPending(new IOException("Discord getrennt"));
    }

    /// <summary>Befehl senden und auf die Antwort mit derselben Nonce warten.</summary>
    public async Task<JsonObject> Send(string cmd, string args, TimeSpan? timeout = null, string? evt = null)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending) _pending[nonce] = tcs;
        var payload = $"{{\"cmd\":\"{cmd}\",\"args\":{args},\"nonce\":\"{nonce}\"" + (evt != null ? $",\"evt\":\"{evt}\"" : "") + "}";
        try
        {
            await WriteFrame(1, payload);
            return await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10));
        }
        finally
        {
            lock (_pending) _pending.Remove(nonce);
        }
    }

    public static string? ErrorText(JsonObject? res) =>
        res?["data"]?["message"]?.GetValue<string>() is { } m ? "Discord: " + m : null;

    private void FailPending(Exception ex)
    {
        lock (_pending)
        {
            foreach (var p in _pending.Values) p.TrySetException(ex);
            _pending.Clear();
        }
    }

    private async Task ReadLoop(NamedPipeClientStream pipe)
    {
        var header = new byte[8];
        try
        {
            while (pipe.IsConnected)
            {
                await ReadExact(pipe, header);
                int op = BitConverter.ToInt32(header, 0), len = BitConverter.ToInt32(header, 4);
                var body = new byte[len];
                await ReadExact(pipe, body);
                if (op == 2) throw new IOException("Discord hat die Verbindung geschlossen: " + Encoding.UTF8.GetString(body));
                if (op == 3) { await WriteFrame(4, Encoding.UTF8.GetString(body)); continue; }   // Ping -> Pong
                if (JsonNode.Parse(body) is not JsonObject msg) continue;

                var cmd = msg["cmd"]?.GetValue<string>();
                var nonce = msg["nonce"]?.GetValue<string>();
                var evt = msg["evt"]?.GetValue<string>();
                TaskCompletionSource<JsonObject>? waiter = null;
                lock (_pending)
                {
                    var key = nonce ?? (evt == "READY" || (cmd == "DISPATCH" && evt == "ERROR") ? "READY" : null);
                    if (key != null && _pending.Remove(key, out var w)) waiter = w;
                }
                if (waiter != null) waiter.TrySetResult(msg);
                else if (cmd == "DISPATCH" && evt != null) Event?.Invoke(evt, msg["data"] as JsonObject);
            }
        }
        catch (Exception ex)
        {
            // Nur melden, wenn das noch die aktuelle Verbindung ist (nicht nach Close/neuem Connect)
            if (ReferenceEquals(pipe, _pipe))
            {
                FailPending(ex);
                Lost?.Invoke();
            }
        }
    }

    private static async Task ReadExact(Stream s, byte[] buf)
    {
        int read = 0;
        while (read < buf.Length)
        {
            int n = await s.ReadAsync(buf.AsMemory(read));
            if (n == 0) throw new IOException("Pipe geschlossen");
            read += n;
        }
    }

    private async Task WriteFrame(int op, string json)
    {
        var pipe = _pipe ?? throw new IOException("Nicht verbunden");
        var body = Encoding.UTF8.GetBytes(json);
        var frame = new byte[8 + body.Length];
        BitConverter.GetBytes(op).CopyTo(frame, 0);
        BitConverter.GetBytes(body.Length).CopyTo(frame, 4);
        body.CopyTo(frame, 8);
        await _writeLock.WaitAsync();
        try { await pipe.WriteAsync(frame); await pipe.FlushAsync(); }
        finally { _writeLock.Release(); }
    }
}
