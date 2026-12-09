using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Text-Chat des eigenen Sprachkanals (gleiche Kanal-ID). Mit "messages.read" liefert GET_CHANNEL die letzten
/// Nachrichten, MESSAGE_CREATE/UPDATE/DELETE halten sie aktuell. Nur lesen, Schreiben erlaubt RPC nicht.
/// </summary>
internal sealed class VoiceChat
{
    private static readonly string[] MessageEvents = ["MESSAGE_CREATE", "MESSAGE_UPDATE", "MESSAGE_DELETE"];
    private const int MaxMessages = 60;
    private static readonly System.Text.RegularExpressions.Regex MentionRx = new(@"<@!?(\d+)>|<@&(\d+)>|<#(\d+)>");
    private static readonly string[] ImageExt = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    private readonly DiscordSession _s;
    private readonly VoiceChannel _voice;
    private readonly Func<string, string, Task<string?>> _authorize;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly List<JsonObject> _messages = new();
    private string? _channel, _error;
    private bool _open, _loading, _authorizing;
    private int _unread;

    /// <param name="authorize">Zusatzrecht einholen (Scope, Text bei Ablehnung) -> Fehlertext oder null.</param>
    public VoiceChat(DiscordSession session, VoiceChannel voice, Func<string, string, Task<string?>> authorize)
    {
        _s = session;
        _voice = voice;
        _authorize = authorize;
    }

    /// <summary>Anteil am Widget-Zustand. Aufruf unter Gate.</summary>
    public void WriteState(JsonObject state) => state["chat"] = new JsonObject
    {
        ["allowed"] = _s.ChatAllowed,
        ["open"] = _open,
        ["authorizing"] = _authorizing,
        ["loading"] = _loading,
        ["error"] = _error,
        ["unread"] = _unread,
        ["channelId"] = _channel,
        ["messages"] = new JsonArray(_messages.Select(m => (JsonNode)m.DeepClone()).ToArray()),
    };

    public async Task Open()
    {
        lock (_s.Gate) { _open = true; _unread = 0; _error = null; }
        _s.RaiseChanged();
        await Sync(force: true);   // beim Oeffnen frisch laden
    }

    public void Close()
    {
        lock (_s.Gate) { _open = false; _unread = 0; }
        _s.RaiseChanged();
    }

    /// <summary>Zusaetzliche Freigabe "Nachrichten lesen" in Discord einholen (Dialog im Discord-Client).</summary>
    public async Task Authorize()
    {
        lock (_s.Gate) { _authorizing = true; _error = null; }
        _s.RaiseChanged();
        var err = await _authorize(DiscordSession.ChatScope, "Discord hat das Lesen von Nachrichten nicht freigegeben.");
        lock (_s.Gate) { _authorizing = false; _error = err; }
        _s.RaiseChanged();
    }

    /// <summary>Nachrichten-Abo auf den aktuellen Sprachkanal ausrichten (und bei Bedarf neu laden).</summary>
    public async Task Sync(bool force = false)
    {
        await _lock.WaitAsync();
        try
        {
            string? want, have;
            lock (_s.Gate) { want = _s.Authenticated && _s.ChatAllowed ? _voice.ChannelId : null; have = _channel; }
            if (want == have && !force) return;
            if (have != null && have != want)
            {
                foreach (var evt in MessageEvents)
                    try { await _s.Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{have}\"}}", evt: evt); } catch { }
            }
            lock (_s.Gate)
            {
                if (have != want) { _messages.Clear(); _unread = 0; }
                _channel = want;
                _loading = want != null;
                _error = null;
            }
            _s.RaiseChanged();
            if (want == null) return;

            if (have != want)
            {
                foreach (var evt in MessageEvents)
                {
                    var r = await _s.Send("SUBSCRIBE", $"{{\"channel_id\":\"{want}\"}}", evt: evt);
                    if (r["evt"].Str() == "ERROR") Log.Write($"Discord: Chat-Abo {evt} – " + DiscordIpc.ErrorText(r));
                }
            }
            var res = await _s.Send("GET_CHANNEL", $"{{\"channel_id\":\"{want}\"}}");
            var list = res["data"]?["messages"] as JsonArray;
            lock (_s.Gate)
            {
                if (_channel != want) return;
                if (res["evt"].Str() == "ERROR") _error = DiscordIpc.ErrorText(res) ?? "Nachrichten konnten nicht geladen werden.";
                // Mit den inzwischen per Ereignis gekommenen Nachrichten zusammenfuehren
                foreach (var m in (list ?? []).OfType<JsonObject>()) Upsert(m);
            }
            if (list == null) Log.Write("Discord: Chat – keine Nachrichten in der Antwort (" + (DiscordIpc.ErrorText(res) ?? "ohne Fehlermeldung") + ")");
        }
        catch (Exception ex)
        {
            lock (_s.Gate) _error = "Chat: " + ex.Message;
            Log.Write("Discord: Chat – " + ex.Message);
        }
        finally
        {
            lock (_s.Gate) _loading = false;
            _lock.Release();
            _s.RaiseChanged();
        }
    }

    /// <summary>Nachrichten im Chat-Kanal. Aufruf unter Gate.</summary>
    public void OnEvent(string evt, JsonObject? data)
    {
        if (_channel == null || data?["channel_id"].Str() != _channel) return;
        switch (evt)
        {
            case "MESSAGE_CREATE":
            case "MESSAGE_UPDATE":
                if (data["message"] is not JsonObject msg) return;
                var added = Upsert(msg);
                // Ungelesen zaehlen, solange der Chat zu ist (eigene Nachrichten nicht)
                if (added && evt == "MESSAGE_CREATE" && !_open && !DiscordFormat.IsBlocked(msg) && msg["author"]?["id"].Str() != _s.UserId)
                    _unread++;
                _s.RaiseChanged();
                break;
            case "MESSAGE_DELETE":
                if (data["message"]?["id"].Str() is not { } id) return;
                _messages.RemoveAll(x => x["id"].Str() == id);
                _s.RaiseChanged();
                break;
        }
    }

    /// <summary>Leitung geschlossen: Abo ist weg, beim naechsten Sync neu abonnieren. Aufruf unter Gate.</summary>
    public void ConnectionClosed() => _channel = null;

    /// <summary>Getrennt. Aufruf unter Gate.</summary>
    public void Reset()
    {
        _messages.Clear();
        _channel = null;
        _unread = 0;
        _loading = false;
    }

    /// <summary>Nachricht einfuegen oder ersetzen (sortiert nach ID = Zeit); true, wenn neu. Aufruf unter Gate.</summary>
    private bool Upsert(JsonObject raw)
    {
        if (MapMessage(raw) is not { } m) return false;
        var id = m["id"].Str()!;
        var i = _messages.FindIndex(x => x["id"].Str() == id);
        if (i >= 0) { _messages[i] = m; return false; }
        static ulong Key(string? s) => ulong.TryParse(s, out var k) ? k : 0;
        var key = Key(id);
        var at = _messages.FindLastIndex(x => Key(x["id"].Str()) < key) + 1;
        _messages.Insert(at, m);
        if (_messages.Count > MaxMessages) _messages.RemoveRange(0, _messages.Count - MaxMessages);
        return true;
    }

    /// <summary>Nachricht fuers Widget: Autor, Zeit, Text, Bilder, Dateinamen.</summary>
    private static JsonObject? MapMessage(JsonObject m)
    {
        if (m["id"].Str() is not { } id) return null;
        var a = m["author"] as JsonObject;

        // Erwaehnungen lesbar machen (Namen kommen in "mentions" mit)
        var names = new Dictionary<string, string>();
        foreach (var u in (m["mentions"] as JsonArray ?? []).OfType<JsonObject>())
            if (u["id"].Str() is { } uid) names[uid] = DiscordFormat.Name(u) ?? "Unbekannt";
        var text = MentionRx.Replace(m["content"].Str() ?? "", x =>
            x.Groups[1].Success ? "@" + names.GetValueOrDefault(x.Groups[1].Value, "Unbekannt")
            : x.Groups[2].Success ? "@Rolle" : "#Kanal");

        var images = new JsonArray();
        var files = new JsonArray();
        foreach (var at in (m["attachments"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var name = at["filename"].Str() ?? "Datei";
            var url = at["proxy_url"].Str() ?? at["url"].Str();
            var isImg = (at["content_type"].Str()?.StartsWith("image/") ?? false) || ImageExt.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
            if (isImg && url != null) images.Add(url);
            else files.Add(name);
        }
        var embeds = new JsonArray();
        foreach (var e in (m["embeds"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var pic = e["image"]?["proxy_url"].Str() ?? e["image"]?["url"].Str() ?? e["thumbnail"]?["proxy_url"].Str() ?? e["thumbnail"]?["url"].Str();
            if (e["type"].Str() is "image" or "gifv") { if (pic != null) images.Add(pic); continue; }
            var title = e["title"].Str();
            var desc = e["description"].Str();
            if (title != null || desc != null)
                embeds.Add(new JsonObject { ["title"] = title, ["text"] = desc?.Length > 400 ? desc[..400] + " …" : desc });
        }
        return new JsonObject
        {
            ["id"] = id,
            ["author"] = DiscordFormat.Name(a, m["nick"].Str()) ?? "Unbekannt",
            ["authorId"] = a?["id"].Str(),
            ["color"] = m["author_color"].Str(),
            ["avatar"] = a == null ? null : DiscordFormat.Avatar(a),
            ["time"] = m["timestamp"].Str(),
            ["edited"] = m["edited_timestamp"].Str() != null,
            ["text"] = text,
            ["images"] = images,
            ["files"] = files,
            ["embeds"] = embeds,
            // Discords eigene Zerlegung (Formatierung, Erwaehnungen mit Namen, Emojis); "text" bleibt als Rueckfall
            ["parsed"] = m["content_parsed"] is JsonArray parsed ? parsed.DeepClone() : null,
            ["blocked"] = DiscordFormat.IsBlocked(m),
        };
    }
}
