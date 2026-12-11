using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Server und Sprachkanaele: Serverliste, Kanalwahl ("Server") mit Live-Belegung, Startseite mit den belegten
/// Sprachkanaelen aller Server.
/// </summary>
internal sealed class ChannelBrowser
{
    // Beitreten/Verlassen (VOICE_STATE_CREATE/DELETE) wird fuer alle Sprachkanaele des angezeigten Servers und den
    // eigenen Kanal abonniert. Die Ereignisse sagen nicht, welcher Kanal gemeint ist, darum wird danach kurz
    // verzoegert neu geladen (mehrere Ereignisse auf einmal = ein Abruf).
    private static readonly string[] PresenceEvents = ["VOICE_STATE_CREATE", "VOICE_STATE_DELETE"];
    private static readonly TimeSpan HomeMinInterval = TimeSpan.FromSeconds(20);

    private readonly DiscordSession _s;
    private readonly VoiceChannel _voice;
    private readonly TextChannels _text;
    private readonly Func<Task> _syncOwn;
    private readonly SemaphoreSlim _scanLimit = new(8, 8);   // GET_CHANNEL kostet ca. 0,3 s; nicht alle auf einmal
    private readonly HashSet<string> _presenceSubs = new();

    private JsonArray? _guilds;
    // Kanalwahl: Sprachkanaele des gerade angesehenen Servers
    private string? _browseGuildId;
    private JsonArray? _browseChannels;
    private List<string> _browseVoiceIds = new();
    private bool _browseLoading;
    // Startseite (Scan auf Anfrage des Widgets)
    private JsonArray? _homeVoice;
    private bool _homeLoading;
    private DateTime _homeAt;
    private bool _refreshPending, _presenceWarned;

    /// <param name="syncOwn">Eigenen Sprachkanal mit Discord abgleichen (Teilnehmer neu, bei Wechsel umstellen).</param>
    public ChannelBrowser(DiscordSession session, VoiceChannel voice, TextChannels text, Func<Task> syncOwn)
    {
        _s = session;
        _voice = voice;
        _text = text;
        _syncOwn = syncOwn;
    }

    /// <summary>Anteil am Widget-Zustand. Aufruf unter Gate.</summary>
    public void WriteState(JsonObject state)
    {
        state["guilds"] = _guilds?.DeepClone();
        state["browse"] = _browseGuildId == null ? null : new JsonObject
        {
            ["guildId"] = _browseGuildId,
            ["loading"] = _browseLoading,
            ["channels"] = _browseChannels?.DeepClone(),
            ["text"] = _text.StateFor(_browseGuildId),
        };
        state["home"] = new JsonObject
        {
            ["loading"] = _homeLoading,
            ["voice"] = _homeVoice?.DeepClone(),
        };
    }

    /// <summary>Servername aus der geladenen Serverliste oder vom eigenen Kanal. Aufruf unter Gate.</summary>
    public string? GuildName(string guildId) =>
        _guilds?.OfType<JsonObject>().FirstOrDefault(g => g["id"].Str() == guildId)?["name"].Str()
        ?? (guildId == _voice.GuildId ? _voice.GuildName : null);

    // ------------------------------------------------------------------ Kanalwahl

    /// <summary>Serverliste laden und den passendsten Server zeigen.</summary>
    public async Task LoadGuilds(string? prefer)
    {
        if (await FetchGuilds() is not { } guilds) return;
        string? first;
        lock (_s.Gate)
        {
            // Zuerst: zuletzt angesehener Server, dann der des aktuellen Sprachkanals, dann der oberste
            // der eigenen Sortierung im Widget (prefer), zuletzt Discords Reihenfolge
            var ids = guilds.Select(g => g?["id"].Str()).ToList();
            first = _browseGuildId ?? _voice.GuildId ?? (prefer != null && ids.Contains(prefer) ? prefer : null) ?? ids.FirstOrDefault();
        }
        _s.RaiseChanged();
        if (first != null) await Browse(first);
    }

    /// <summary>Sprach- und Textkanaele eines Servers samt Leuten darin laden.</summary>
    public async Task Browse(string guildId)
    {
        if (!DiscordFormat.IsId(guildId)) return;
        lock (_s.Gate)
        {
            if (_browseGuildId != guildId) _browseChannels = null;
            _browseGuildId = guildId;
            _browseLoading = true;
        }
        _s.RaiseChanged();
        try
        {
            var res = await _s.Send("GET_CHANNELS", $"{{\"guild_id\":\"{guildId}\"}}");
            var all = (res["data"]?["channels"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var textTask = _text.Load(guildId, all);
            var voice = VoiceIds(all);
            var channels = await VoiceChannels(voice);
            bool current;
            lock (_s.Gate)
            {
                current = _browseGuildId == guildId;
                if (current) { _browseChannels = channels; _browseVoiceIds = voice; }
            }
            if (current) await SyncPresence();
            await textTask;
            string? shown;
            lock (_s.Gate) shown = _browseGuildId;
            await _text.SyncSubs(shown);
        }
        finally
        {
            lock (_s.Gate) if (_browseGuildId == guildId) _browseLoading = false;
            _s.RaiseChanged();
        }
    }

    /// <summary>Nach dem eigenen Kanalwechsel: Kanalliste und Startseite nachziehen (man selbst ist jetzt woanders).</summary>
    public async Task FollowChannelSwitch()
    {
        string? bg;
        lock (_s.Gate) bg = _browseGuildId;
        if (bg != null)
        {
            await Browse(bg);
            // Discord aktualisiert die Kanal-Belegung leicht verzoegert -> kurz danach nochmal
            await Task.Delay(1500, _s.Life);
            lock (_s.Gate) bg = _browseGuildId;
            if (bg != null && _s.Authenticated) await Browse(bg);
        }
        bool home;
        lock (_s.Gate) home = _homeVoice != null;
        if (home && _s.Authenticated) { await Task.Delay(1500, _s.Life); await LoadHome(force: true); }
    }

    /// <summary>Serverliste holen und merken; null bei Fehler.</summary>
    private async Task<JsonArray?> FetchGuilds()
    {
        var res = await _s.Send("GET_GUILDS", "{}");
        if (res["data"]?["guilds"] is not JsonArray list) { Log.Write("Discord: Serverliste – " + DiscordIpc.ErrorText(res)); return null; }
        var guilds = new JsonArray(list.OfType<JsonObject>().Select(g => (JsonNode)new JsonObject
        {
            ["id"] = g["id"].Str(),
            ["name"] = g["name"].Str(),
            ["icon"] = g["icon_url"].Str(),
        }).ToArray());
        lock (_s.Gate) _guilds = guilds;
        return guilds;
    }

    /// <summary>Ids der Sprach- und Stage-Kanaele aus GET_CHANNELS.</summary>
    private static List<string> VoiceIds(IEnumerable<JsonObject> all) => all
        .Where(c => c["type"].Int(-1) is 2 or 13)
        .Select(c => c["id"].Str())
        .OfType<string>()
        .ToList();

    /// <summary>Sprachkanaele mit den Leuten darin (GET_CHANNEL je Kanal, parallel, nach Position sortiert).</summary>
    private async Task<JsonArray> VoiceChannels(IEnumerable<string> ids)
    {
        var details = await Task.WhenAll(ids.Select(async id =>
        {
            await _scanLimit.WaitAsync(_s.Life);
            try { return (await _s.Send("GET_CHANNEL", $"{{\"channel_id\":\"{id}\"}}"))["data"] as JsonObject; }
            catch { return null; }
            finally { _scanLimit.Release(); }
        }));
        string? me, myChannel;
        lock (_s.Gate) { me = _s.UserId; myChannel = _voice.ChannelId; }
        return new JsonArray(details.OfType<JsonObject>()
            .Where(c => c["id"].Str() != null)
            .OrderBy(c => c["position"].Int())
            .Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c["id"].Str(),
                ["name"] = c["name"].Str(),
                ["members"] = new JsonArray((c["voice_states"] as JsonArray ?? [])
                    .OfType<JsonObject>()
                    .Where(s => s["user"] is JsonObject)
                    // Discord meldet einen kurz nach dem Verlassen noch im alten Kanal -> selbst nur dort, wo man wirklich ist
                    .Where(s => s["user"]?["id"].Str() != me || c["id"].Str() == myChannel)
                    .Select(s => (JsonNode)new JsonObject
                    {
                        ["id"] = s["user"]?["id"].Str(),
                        ["name"] = DiscordFormat.Name(s["user"] as JsonObject, s["nick"].Str()),
                        ["avatar"] = DiscordFormat.Avatar((JsonObject)s["user"]!),
                    }).ToArray()),
            }).ToArray());
    }

    // ------------------------------------------------------------------ Startseite

    /// <summary>
    /// Alle Server nach belegten Sprachkanaelen durchsuchen. RPC meldet Beitritte nur fuer abonnierte Kanaele,
    /// darum fragt das Widget regelmaessig, solange die Startseite sichtbar ist (hoechstens alle 20 s).
    /// </summary>
    public async Task LoadHome(bool force)
    {
        lock (_s.Gate)
        {
            if (_homeLoading || (!force && _homeVoice != null && DateTime.Now - _homeAt < HomeMinInterval)) return;
            _homeLoading = true;
        }
        _s.RaiseChanged();
        try
        {
            if (await FetchGuilds() is not { } guilds) return;
            var found = await Task.WhenAll(guilds.OfType<JsonObject>().Select(async g =>
            {
                if (g["id"].Str() is not { } gid || !DiscordFormat.IsId(gid)) return new List<JsonObject>();
                try
                {
                    var res = await _s.Send("GET_CHANNELS", $"{{\"guild_id\":\"{gid}\"}}");
                    var chans = await VoiceChannels(VoiceIds((res["data"]?["channels"] as JsonArray ?? []).OfType<JsonObject>()));
                    return chans.OfType<JsonObject>()
                        .Where(c => c["members"] is JsonArray m && m.Count > 0)
                        // Kopie: c haengt noch in chans und darf nur in einem JsonArray stecken
                        .Select(c => (JsonObject)c.DeepClone())
                        .Select(c =>
                        {
                            c["guildId"] = gid;
                            c["guild"] = g["name"].Str();
                            c["guildIcon"] = g["icon"].Str();
                            return c;
                        }).ToList();
                }
                catch (Exception ex) { Log.Write("Discord: Startseite – " + ex.Message); return new List<JsonObject>(); }
            }));
            var voice = new JsonArray(found.SelectMany(l => l).Select(c => (JsonNode)c).ToArray());
            lock (_s.Gate) { _homeVoice = voice; _homeAt = DateTime.Now; }
        }
        finally
        {
            lock (_s.Gate) _homeLoading = false;
            _s.RaiseChanged();
        }
    }

    // ------------------------------------------------------------------ Live-Belegung

    /// <summary>Beitreten/Verlassen fuer die angezeigten Sprachkanaele und den eigenen abonnieren.</summary>
    public async Task SyncPresence()
    {
        await _s.SubLock.WaitAsync();
        try
        {
            HashSet<string> want;
            lock (_s.Gate)
            {
                want = new HashSet<string>(_browseVoiceIds);
                if (_voice.ChannelId is { } own) want.Add(own);
            }
            foreach (var id in _presenceSubs.Where(s => !want.Contains(s)).ToList())
            {
                foreach (var evt in PresenceEvents)
                    try { await _s.Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: evt); } catch { }
                _presenceSubs.Remove(id);
            }
            foreach (var id in want.Where(s => !_presenceSubs.Contains(s)).ToList())
            {
                foreach (var evt in PresenceEvents)
                {
                    var r = await _s.Send("SUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: evt);
                    if (r["evt"].Str() == "ERROR" && !_presenceWarned)
                    {
                        _presenceWarned = true;
                        Log.Write("Discord: Live-Belegung – " + DiscordIpc.ErrorText(r));
                    }
                }
                _presenceSubs.Add(id);
            }
        }
        catch (Exception ex) { Log.Write("Discord: Live-Belegung – " + ex.Message); }
        finally { _s.SubLock.Release(); }
    }

    /// <summary>Ereignisse zu Servern und Belegung. Aufruf unter Gate.</summary>
    public void OnEvent(string evt, JsonObject? data)
    {
        switch (evt)
        {
            case "VOICE_STATE_CREATE":
            case "VOICE_STATE_DELETE":
                // Jemand ist irgendwo beigetreten oder gegangen (eigener oder ein angezeigter Kanal) -> neu laden
                ScheduleRefresh();
                break;
            case "GUILD_CREATE":
                // Neuem Server beigetreten: Serverliste neu laden, falls sie schon da ist
                if (_guilds != null) _ = Task.Run(async () => { try { await LoadGuilds(null); } catch (Exception ex) { Log.Write("Discord: Serverliste – " + ex.Message); } });
                break;
            case "CHANNEL_CREATE":
                // Neuer Kanal (Direktnachrichten ausgenommen): angezeigten Server neu laden
                if (data?["type"].Int(-1) is 0 or 2 or 5 or 13 && _browseGuildId != null) ScheduleRefresh();
                break;
        }
    }

    /// <summary>Eigenen Kanal und angezeigte Kanalliste kurz verzoegert neu laden.</summary>
    private void ScheduleRefresh()
    {
        if (_refreshPending) return;
        _refreshPending = true;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(350, _s.Life);
                _refreshPending = false;
                if (!_s.Authenticated) return;
                string? ch, bg;
                lock (_s.Gate) { ch = _voice.ChannelId; bg = _browseGuildId; }
                // Auch wenn man selbst verschoben wurde: Dann kommt nur VOICE_STATE_DELETE aus dem alten Kanal
                if (ch != null) await _syncOwn();
                if (bg != null) await Browse(bg);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _refreshPending = false; Log.Write("Discord: Aktualisieren – " + ex.Message); }
        });
    }

    /// <summary>Leitung geschlossen: Abos gelten nur fuer die jeweilige Verbindung.</summary>
    public void ConnectionClosed() => _presenceSubs.Clear();

    /// <summary>Getrennt: Kanalwahl leeren; abgemeldet: auch die Startseite. Aufruf unter Gate.</summary>
    public void Reset(bool signedOut)
    {
        _guilds = null;
        _browseGuildId = null;
        _browseChannels = null;
        _browseLoading = false;
        if (signedOut) _homeVoice = null;
    }
}
