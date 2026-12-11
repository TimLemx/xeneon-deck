using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Eigener Sprachkanal: Teilnehmer, wer spricht, Mikrofon/Kopfhoerer, Lautstaerke und Stumm pro Person, Ping.
/// </summary>
internal sealed class VoiceChannel
{
    // Nur fuer den eigenen Kanal; Beitreten/Verlassen laufen ueber ChannelBrowser.SyncPresence
    private static readonly string[] ChannelEvents = ["VOICE_STATE_UPDATE", "SPEAKING_START", "SPEAKING_STOP"];

    private readonly DiscordSession _s;
    private readonly Dictionary<string, JsonObject> _members = new();
    private readonly HashSet<string> _speaking = new();
    // Gemerkte Werte (DiscordAccount.VoicePrefs) je Verbindung nur einmal pruefen, siehe CheckVoicePref
    private readonly HashSet<string> _prefChecked = new();
    private bool _mute, _deaf;
    private string? _channelName;
    private string? _connState;   // Verbindung zum Sprachserver (VOICE_CONNECTION_STATUS)
    private int _ping;

    public VoiceChannel(DiscordSession session) => _s = session;

    /// <summary>Aktueller Sprachkanal und sein Server; unter der Sperre lesen, wenn es auf den genauen Stand ankommt.</summary>
    public string? ChannelId { get; private set; }
    public string? GuildId { get; private set; }
    public string? GuildName { get; private set; }

    /// <summary>Anteil am Widget-Zustand. Aufruf unter Gate.</summary>
    public void WriteState(JsonObject state)
    {
        state["mute"] = _mute;
        state["deaf"] = _deaf;
        state["channel"] = ChannelId == null ? null : new JsonObject { ["id"] = ChannelId, ["name"] = _channelName, ["guild"] = GuildName, ["guildId"] = GuildId };
        state["members"] = new JsonArray(_members.Values
            .OrderBy(m => m["name"].Str(), StringComparer.CurrentCultureIgnoreCase)
            .Select(m =>
            {
                var c = (JsonObject)m.DeepClone();
                c["speaking"] = _speaking.Contains(c["id"].Str()!);
                return (JsonNode)c;
            }).ToArray());
        state["conn"] = ChannelId == null || _connState == null ? null : new JsonObject { ["state"] = _connState, ["ping"] = _ping };
    }

    /// <summary>
    /// Den Kanal holen, in dem man gerade ist (null: keiner). Nicht per GET_CHANNEL: Das lehnt Discord fuer Kanaele
    /// ab, die man nicht selbst betreten darf (z. B. hineingeschoben worden), und die Teilnehmer fehlten.
    /// </summary>
    public async Task<JsonObject?> FetchSelected()
    {
        var res = await _s.Send("GET_SELECTED_VOICE_CHANNEL", "{}");
        if (res["evt"].Str() == "ERROR")
            throw new InvalidOperationException(DiscordIpc.ErrorText(res) ?? "eigener Sprachkanal nicht abrufbar");
        return res["data"] as JsonObject;
    }

    /// <summary>Auf einen anderen (oder keinen) Sprachkanal umstellen: Abos, Teilnehmer, Servername.</summary>
    public async Task Switch(JsonObject? channel)
    {
        var newId = channel?["id"].Str();
        if (ChannelId is { } old && old != newId)
        {
            foreach (var evt in ChannelEvents)
                try { await _s.Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{old}\"}}", evt: evt); } catch { }
        }
        lock (_s.Gate)
        {
            _members.Clear();
            _speaking.Clear();
            ChannelId = newId;
            _channelName = channel?["name"].Str();
            GuildName = null;
            GuildId = channel?["guild_id"].Str();
            if (channel?["voice_states"] is JsonArray states)
                foreach (var st in states.OfType<JsonObject>()) UpsertMember(st);
        }
        if (newId == null) return;
        foreach (var evt in ChannelEvents)
        {
            var r = await _s.Send("SUBSCRIBE", $"{{\"channel_id\":\"{newId}\"}}", evt: evt);
            if (r["evt"].Str() == "ERROR") Log.Write($"Discord: Abo {evt} – " + DiscordIpc.ErrorText(r));
        }
        if (GuildId is { } gid)
        {
            try
            {
                var g = await _s.Send("GET_GUILD", $"{{\"guild_id\":\"{gid}\",\"timeout\":5}}");
                lock (_s.Gate) GuildName = g["data"]?["name"].Str();
            }
            catch { }
        }
    }

    /// <summary>
    /// Teilnehmer aus <paramref name="channel"/> (von <see cref="FetchSelected"/>) neu uebernehmen. false: Das ist
    /// nicht mehr der eigene Kanal, der Aufrufer muss per <see cref="Switch"/> umstellen.
    /// </summary>
    public bool Refresh(JsonObject? channel)
    {
        lock (_s.Gate)
        {
            if (ChannelId != channel?["id"].Str()) return false;
            if (channel?["voice_states"] is not JsonArray states) return true;
            _members.Clear();
            foreach (var st in states.OfType<JsonObject>()) UpsertMember(st);
            _speaking.IntersectWith(_members.Keys);
        }
        _s.RaiseChanged();
        return true;
    }

    // ------------------------------------------------------------------ Befehle

    public Task ToggleMute() => _s.Send("SET_VOICE_SETTINGS", $"{{\"mute\":{Lower(!_mute)}}}");
    public Task ToggleDeaf() => _s.Send("SET_VOICE_SETTINGS", $"{{\"deaf\":{Lower(!_deaf)}}}");
    public Task Leave() => _s.Send("SELECT_VOICE_CHANNEL", "{\"channel_id\":null,\"force\":true}");

    public async Task Join(string channelId)
    {
        // force: auch wechseln, wenn man schon in einem anderen Sprachkanal ist
        // navigate: Discord zeigt den Kanal auch an (dort sind z. B. laufende Streams einen Klick entfernt)
        var res = await _s.Send("SELECT_VOICE_CHANNEL", $"{{\"channel_id\":\"{channelId}\",\"force\":true,\"navigate\":true,\"timeout\":10}}", TimeSpan.FromSeconds(15));
        if (res["evt"].Str() == "ERROR") Log.Write("Discord: Beitreten – " + DiscordIpc.ErrorText(res));
    }

    public async Task SetUserVolume(string userId, int volume)
    {
        await _s.Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{userId}\",\"volume\":{volume}}}");
        lock (_s.Gate) if (_members.TryGetValue(userId, out var m)) { RememberVoice(userId, m, volume, null); m["volume"] = volume; }
        _s.Account.Save();
    }

    public async Task ToggleUserMute(string userId)
    {
        JsonObject? m;
        bool muted;
        lock (_s.Gate) muted = !(_members.TryGetValue(userId, out m) && m["localMute"].Bool());
        await _s.Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{userId}\",\"mute\":{Lower(muted)}}}");
        lock (_s.Gate) if (m != null) { RememberVoice(userId, m, null, muted); m["localMute"] = muted; }
        _s.Account.Save();
        _s.RaiseChanged();
    }

    private static string Lower(bool b) => b ? "true" : "false";

    // ------------------------------------------------------------------ Ereignisse

    public void ApplySettings(JsonObject? d)
    {
        if (d == null) return;
        lock (_s.Gate)
        {
            _mute = d["mute"].Bool(_mute);
            _deaf = d["deaf"].Bool(_deaf);
        }
    }

    /// <summary>Ereignisse des eigenen Kanals. Aufruf unter Gate.</summary>
    public void OnEvent(string evt, JsonObject? data)
    {
        switch (evt)
        {
            case "VOICE_SETTINGS_UPDATE":
                ApplySettings(data);
                _s.RaiseChanged();
                break;
            case "VOICE_STATE_UPDATE":
                // kommt nur aus dem eigenen Kanal (Stumm/Taub der Teilnehmer)
                if (data != null) UpsertMember(data);
                _s.RaiseChanged();
                break;
            case "VOICE_STATE_DELETE":
                if (data?["user"]?["id"].Str() is { } uid) { _members.Remove(uid); _speaking.Remove(uid); }
                _s.RaiseChanged();
                break;
            case "SPEAKING_START":
                if (data?["user_id"].Str() is { } s1 && _speaking.Add(s1)) _s.RaiseChanged();
                break;
            case "SPEAKING_STOP":
                if (data?["user_id"].Str() is { } s2 && _speaking.Remove(s2)) _s.RaiseChanged();
                break;
            case "VOICE_CONNECTION_STATUS":
                var st = data?["state"].Str();
                // last_ping ist die letzte Messung; average_ping mittelt ueber die ganze Verbindung und bewegt sich kaum
                var ping = (data?["last_ping"] ?? data?["average_ping"]).Int();
                // Das Ereignis kommt alle paar Sekunden, gleicher Wert -> nicht neu zeichnen
                if (st != _connState || ping != _ping) { _connState = st; _ping = ping; _s.RaiseChanged(); }
                break;
        }
    }

    /// <summary>Leitung geschlossen: gemerkte Werte nach neuer Verbindung wieder pruefen. Aufruf unter Gate.</summary>
    public void ConnectionClosed()
    {
        _prefChecked.Clear();
        _connState = null;
    }

    /// <summary>Getrennt: kein Kanal mehr. Aufruf unter Gate.</summary>
    public void Reset()
    {
        ChannelId = _channelName = GuildName = GuildId = null;
        _members.Clear();
        _speaking.Clear();
    }

    private void UpsertMember(JsonObject s)
    {
        if (s["user"] is not JsonObject u || u["id"].Str() is not { } id) return;
        var vs = s["voice_state"] as JsonObject;
        _members[id] = new JsonObject
        {
            ["id"] = id,
            ["name"] = DiscordFormat.Name(u, s["nick"].Str()),
            ["avatar"] = DiscordFormat.Avatar(u),
            ["mute"] = vs?["mute"].Bool() == true || vs?["self_mute"].Bool() == true || vs?["suppress"].Bool() == true,
            ["deaf"] = vs?["deaf"].Bool() == true || vs?["self_deaf"].Bool() == true,
            ["volume"] = s["volume"].Int(100),
            ["localMute"] = s["mute"].Bool(),
            ["self"] = id == _s.UserId,
        };
        ApplyVoicePref(id, _members[id]);
    }

    // ------------------------------------------------------------------ Gemerkte Lautstaerken
    // Discord setzt per RPC geaenderte Einstellungen zurueck, wenn sich die App trennt. Darum merkt sich das
    // Widget seine Werte (DiscordAccount.VoicePrefs: userId -> volume, mute, beforeVolume, beforeMute) und
    // setzt sie beim ersten Wiedersehen je Verbindung neu.

    /// <summary>Was beim ersten Wiedersehen einer Person zu tun ist.</summary>
    internal enum PrefAction
    {
        /// <summary>Discord hat noch den Wert aus dem Widget.</summary>
        None,
        /// <summary>Discord ist auf den Stand davor zurueckgefallen: neu setzen.</summary>
        Apply,
        /// <summary>In Discord selbst geaendert: das gilt, vergessen.</summary>
        Forget,
    }

    internal static PrefAction CheckVoicePref(JsonObject pref, int volume, bool mute)
    {
        if (volume == pref["volume"].Int(100) && mute == pref["mute"].Bool()) return PrefAction.None;
        if (volume == pref["beforeVolume"].Int(100) && mute == pref["beforeMute"].Bool()) return PrefAction.Apply;
        return PrefAction.Forget;
    }

    /// <summary>Im Widget gesetzten Wert merken, beim ersten Mal auch den Stand davor. Aufruf unter Gate.</summary>
    private void RememberVoice(string uid, JsonObject member, int? volume, bool? mute)
    {
        var prefs = _s.Account.VoicePrefs;
        if (prefs[uid] is not JsonObject p)
        {
            prefs[uid] = p = new JsonObject
            {
                ["beforeVolume"] = member["volume"].Int(100),
                ["beforeMute"] = member["localMute"].Bool(),
            };
        }
        p["volume"] = volume ?? member["volume"].Int(100);
        p["mute"] = mute ?? member["localMute"].Bool();
        _prefChecked.Add(uid);
    }

    /// <summary>Gemerkte Werte fuer eine Person pruefen und bei Bedarf neu setzen. Aufruf unter Gate.</summary>
    private void ApplyVoicePref(string id, JsonObject member)
    {
        var prefs = _s.Account.VoicePrefs;
        if (member["self"].Bool() || !_prefChecked.Add(id) || prefs[id] is not JsonObject pref) return;
        switch (CheckVoicePref(pref, member["volume"].Int(100), member["localMute"].Bool()))
        {
            case PrefAction.Forget:
                prefs.Remove(id);
                _ = Task.Run(_s.Account.Save);
                break;
            case PrefAction.Apply:
                var v = pref["volume"].Int(100);
                var m = pref["mute"].Bool();
                member["volume"] = v;
                member["localMute"] = m;
                _ = Task.Run(async () =>
                {
                    try { await _s.Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{id}\",\"volume\":{v},\"mute\":{Lower(m)}}}"); }
                    catch (Exception ex) { Log.Write("Discord: Lautstaerke wiederherstellen – " + ex.Message); }
                });
                break;
        }
    }
}
