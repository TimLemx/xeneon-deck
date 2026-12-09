using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Textkanaele je Server fuer die Kanalwahl: "neu" und "@". GET_CHANNELS liefert nur Name und Typ, die neuesten
/// Nachrichten kommen per GET_CHANNEL; das ist teuer (ca. 0,3 s je Kanal), darum nur beim ersten Ansehen und nach
/// 10 Minuten. Danach halten MESSAGE_CREATE-Abos fuer die Textkanaele des angezeigten Servers den Stand aktuell.
/// </summary>
internal sealed class TextChannels
{
    /// <summary>
    /// Neueste Nachricht anderer, neueste Erwaehnung, neueste eigene Nachricht. Gelesen/ungelesen kennt RPC
    /// nicht; das Widget vergleicht mit dem, was es zuletzt gesehen hat.
    /// </summary>
    internal sealed class Channel
    {
        public required string Id, GuildId;
        public string? Name, Last, Mention, Own;
        public int Position, Order;
        public bool News, Loaded;
    }

    private readonly DiscordSession _s;
    private readonly Dictionary<string, Channel> _all = new();
    private readonly Dictionary<string, DateTime> _loaded = new();   // Server -> wann die Nachrichten zuletzt geholt wurden
    private readonly HashSet<string> _subs = new();

    public TextChannels(DiscordSession session) => _s = session;

    /// <summary>Alle bekannten Textkanaele. Aufruf unter Gate.</summary>
    public IReadOnlyCollection<Channel> All => _all.Values;

    /// <summary>Textkanaele eines Servers fuers Widget, in Discords Reihenfolge. Aufruf unter Gate.</summary>
    public JsonArray StateFor(string guildId) => new(_all.Values
        .Where(t => t.GuildId == guildId)
        .OrderBy(t => t.Position).ThenBy(t => t.Order)
        .Select(t => (JsonNode)new JsonObject
        {
            ["id"] = t.Id, ["name"] = t.Name, ["news"] = t.News,
            ["last"] = t.Last, ["mention"] = t.Mention, ["own"] = t.Own, ["loaded"] = t.Loaded,
        }).ToArray());

    /// <summary>Textkanaele eines Servers aus GET_CHANNELS uebernehmen und bei Bedarf deren Nachrichten holen.</summary>
    public async Task Load(string guildId, List<JsonObject> channels)
    {
        var list = channels.Select((c, i) => (c, i))
            .Where(x => x.c["type"].Int(-1) is 0 or 5)   // Text- und Ankuendigungskanaele
            .ToList();
        List<string> fetch;
        lock (_s.Gate)
        {
            var ids = list.Select(x => x.c["id"].Str()).OfType<string>().ToHashSet();
            foreach (var gone in _all.Values.Where(t => t.GuildId == guildId && !ids.Contains(t.Id)).Select(t => t.Id).ToList()) _all.Remove(gone);
            foreach (var (c, i) in list)
            {
                if (c["id"].Str() is not { } id) continue;
                if (!_all.TryGetValue(id, out var t)) _all[id] = t = new Channel { Id = id, GuildId = guildId };
                t.Name = c["name"].Str();
                t.News = c["type"].Int() == 5;
                t.Order = i;
            }
            var allowed = _s.ChatAllowed;
            var stale = !_loaded.TryGetValue(guildId, out var at) || DateTime.UtcNow - at > TimeSpan.FromMinutes(10);
            if (stale && allowed) _loaded[guildId] = DateTime.UtcNow;
            // Alle nach 10 Minuten, dazwischen nur neu dazugekommene Kanaele (CHANNEL_CREATE)
            fetch = !allowed ? [] : list.Select(x => x.c["id"].Str()).OfType<string>()
                .Where(id => stale || !_all[id].Loaded).ToList();
        }
        if (fetch.Count == 0) return;
        using var gate = new SemaphoreSlim(6);   // nicht alle Kanaele auf einmal anfragen
        await Task.WhenAll(fetch.Select(async id =>
        {
            await gate.WaitAsync();
            try
            {
                var data = (await _s.Send("GET_CHANNEL", $"{{\"channel_id\":\"{id}\"}}"))["data"] as JsonObject;
                lock (_s.Gate)
                {
                    if (data == null || !_all.TryGetValue(id, out var t)) return;
                    if (data["position"] is not null) t.Position = data["position"].Int();
                    foreach (var m in (data["messages"] as JsonArray ?? []).OfType<JsonObject>()) NoteMessage(t, m);
                    t.Loaded = true;
                }
            }
            catch (Exception ex) { Log.Write("Discord: Textkanal – " + ex.Message); }
            finally { gate.Release(); }
        }));
        _s.RaiseChanged();
    }

    /// <summary>MESSAGE_CREATE fuer die Textkanaele des angezeigten Servers abonnieren (nur mit "messages.read").</summary>
    public async Task SyncSubs(string? guildId)
    {
        await _s.SubLock.WaitAsync();
        try
        {
            HashSet<string> want;
            lock (_s.Gate)
                want = _s.ChatAllowed && guildId != null
                    ? _all.Values.Where(t => t.GuildId == guildId).Select(t => t.Id).ToHashSet()
                    : [];
            foreach (var id in _subs.Where(s => !want.Contains(s)).ToList())
            {
                try { await _s.Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: "MESSAGE_CREATE"); } catch { }
                _subs.Remove(id);
            }
            foreach (var id in want.Where(s => !_subs.Contains(s)).ToList())
            {
                var r = await _s.Send("SUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: "MESSAGE_CREATE");
                if (r["evt"].Str() == "ERROR") { Log.Write("Discord: Textkanal-Abo – " + DiscordIpc.ErrorText(r)); break; }
                _subs.Add(id);
            }
        }
        catch (Exception ex) { Log.Write("Discord: Textkanal-Abos – " + ex.Message); }
        finally { _s.SubLock.Release(); }
    }

    /// <summary>Neue Nachricht in einem bekannten Textkanal; true, wenn sie hierher gehoert. Aufruf unter Gate.</summary>
    public bool OnEvent(string evt, JsonObject? data)
    {
        if (evt != "MESSAGE_CREATE" || data?["channel_id"].Str() is not { } id || !_all.TryGetValue(id, out var t) || data["message"] is not JsonObject m)
            return false;
        NoteMessage(t, m);
        _s.RaiseChanged();
        return true;
    }

    /// <summary>Leitung geschlossen: Abos gelten nur fuer die jeweilige Verbindung.</summary>
    public void ConnectionClosed() => _subs.Clear();

    /// <summary>Getrennt: verpasste Nachrichten beim naechsten Ansehen nachholen; abgemeldet: alles vergessen. Aufruf unter Gate.</summary>
    public void Reset(bool signedOut)
    {
        _loaded.Clear();
        if (signedOut) _all.Clear();
    }

    /// <summary>Neueste Nachricht, Erwaehnung und eigene Nachricht nachfuehren. Aufruf unter Gate.</summary>
    private void NoteMessage(Channel t, JsonObject m)
    {
        if (m["id"].Str() is not { } id || DiscordFormat.IsBlocked(m)) return;
        var me = _s.UserId;
        if (m["author"]?["id"].Str() == me) { t.Own = DiscordFormat.MaxId(t.Own, id); return; }
        t.Last = DiscordFormat.MaxId(t.Last, id);
        if (DiscordFormat.MentionsMe(m, me)) t.Mention = DiscordFormat.MaxId(t.Mention, id);
    }
}
