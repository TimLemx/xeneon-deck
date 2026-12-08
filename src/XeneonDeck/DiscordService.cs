using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XeneonDeck;

/// <summary>
/// Verbindung zum laufenden Discord-Client ueber dessen lokale RPC-Schnittstelle (Named Pipe
/// "discord-ipc-N"). Liefert den aktuellen Sprachkanal mit Teilnehmern, wer spricht, und schaltet
/// Mikrofon/Kopfhoerer, Auflegen und Lautstaerke pro Person. Startseite: README.md, Abschnitt "Discord".
/// Benoetigt eine eigene Discord-App (Client ID + Secret); RPC ist fuer den App-Besitzer freigegeben.
/// </summary>
internal sealed class DiscordService : IDisposable
{
    // rpc.notifications.read: Benachrichtigungen (Direktnachrichten, Erwaehnungen) fuer die Anzeige im Widget
    private const string Scopes = "[\"rpc\",\"rpc.voice.read\",\"rpc.voice.write\",\"rpc.notifications.read\",\"identify\"]";
    // Zusaetzlich auf Wunsch: messages.read (Text-Chat, neue Nachrichten in Textkanaelen; Schreiben kann RPC nicht)
    private const string ChatScope = "messages.read";
    private const int MaxNotes = 20;
    private static readonly string[] MessageEvents = ["MESSAGE_CREATE", "MESSAGE_UPDATE", "MESSAGE_DELETE"];
    private const int MaxMessages = 60;
    private const string RedirectUri = "http://localhost";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static string StoreFile => Path.Combine(AppPaths.ConfigDir, "discord.json");

    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _life = new();
    private readonly DiscordIpc _ipc = new();

    private string? _clientId, _clientSecret, _accessToken, _refreshToken;
    private string? _scope;   // vom Token gewaehrte Berechtigungen (durch Leerzeichen getrennt)
    private DateTime _expiresAt;
    private bool _running, _authenticated;
    private volatile bool _reauth;   // Freigabe wird gerade neu eingeholt -> Verbindungsschleife haelt still
    private string _status = "Nicht verbunden";

    // Zustand
    private JsonObject? _user;
    private bool _mute, _deaf;
    private string? _channelId, _channelName, _guildName, _guildId;
    // Kanalwahl: Server-Liste und Sprachkanaele des gerade angesehenen Servers
    private JsonArray? _guilds;
    private string? _browseGuildId;
    private JsonArray? _browseChannels;
    private bool _browseLoading;
    private readonly Dictionary<string, JsonObject> _members = new();
    private readonly HashSet<string> _speaking = new();
    // Text-Chat des aktuellen Sprachkanals
    private readonly List<JsonObject> _chat = new();
    private string? _chatChannel, _chatError;
    private bool _chatOpen, _chatLoading, _chatAuthorizing;
    private int _chatUnread;
    private readonly SemaphoreSlim _chatLock = new(1, 1);
    // Textkanaele je Server: neueste Nachricht anderer, neueste Erwaehnung, neueste eigene Nachricht.
    // Gelesen/ungelesen kennt RPC nicht; das Widget vergleicht mit dem, was es zuletzt gesehen hat.
    private sealed class TextChannel
    {
        public required string Id, GuildId;
        public string? Name, Last, Mention, Own;
        public int Position, Order;
        public bool News, Loaded;
    }
    private readonly Dictionary<string, TextChannel> _text = new();
    private readonly Dictionary<string, DateTime> _textLoaded = new();   // Server -> wann die Nachrichten zuletzt geholt wurden
    private readonly HashSet<string> _textSubs = new();
    // Startseite: belegte Sprachkanaele aller Server (Scan auf Anfrage des Widgets)
    private JsonArray? _homeVoice;
    private bool _homeLoading;
    private DateTime _homeAt;
    private static readonly TimeSpan HomeMinInterval = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _scanLimit = new(8, 8);   // GET_CHANNEL kostet ca. 0,3 s; nicht alle auf einmal
    // Benachrichtigungen (NOTIFICATION_CREATE), neueste zuerst
    private readonly List<JsonObject> _notes = new();
    // Kanal, den Discord gerade im Vordergrund zeigt (aus dem Fenstertitel; gilt als gelesen)
    private readonly System.Threading.Timer _focusTimer;
    private string? _focusChannel;
    private uint _fgPid;
    private bool _fgIsDiscord;
    // Im Widget gesetzte Lautstaerke/Stumm pro Person: userId -> { volume, mute, beforeVolume, beforeMute }.
    // Discord setzt per RPC geaenderte Einstellungen zurueck, wenn sich die App trennt; beim ersten
    // Wiedersehen je Verbindung wird darum neu gesetzt (siehe CheckVoicePref).
    private JsonObject _voicePrefs = new();
    private readonly HashSet<string> _prefChecked = new();
    // Verbindung zum Sprachserver (VOICE_CONNECTION_STATUS)
    private string? _connState;
    private int _ping;
    private readonly object _gate = new();   // Zustand wird vom Lese-Thread und der Oberflaeche benutzt
    private readonly object _saveLock = new();   // discord.json wird auch aus Hintergrund-Tasks geschrieben

    public event Action? Changed;

    public DiscordService(SynchronizationContext ui)
    {
        _ui = ui;
        _ipc.Event += OnEvent;
        _ipc.Lost += () => _authenticated = false;
        _focusTimer = new System.Threading.Timer(_ => CheckFocus(), null, 1000, 1000);
        Load();
        if (_refreshToken != null) Start();
    }

    public bool Configured => _clientId != null && _refreshToken != null;

    /// <summary>Zustand fuer Widget und Einstellungen (ohne Tokens).</summary>
    public JsonObject State()
    {
        lock (_gate) return BuildState();
    }

    private JsonObject BuildState()
    {
        var members = new JsonArray(_members.Values
            .OrderBy(m => m["name"]?.GetValue<string>(), StringComparer.CurrentCultureIgnoreCase)
            .Select(m =>
            {
                var c = (JsonObject)m.DeepClone();
                c["speaking"] = _speaking.Contains(c["id"]!.GetValue<string>());
                return (JsonNode)c;
            }).ToArray());
        return new JsonObject
        {
            ["configured"] = Configured,
            ["connected"] = _authenticated,
            ["status"] = _status,
            ["clientId"] = _clientId,
            ["user"] = _user?.DeepClone(),
            ["mute"] = _mute,
            ["deaf"] = _deaf,
            ["channel"] = _channelId == null ? null : new JsonObject { ["id"] = _channelId, ["name"] = _channelName, ["guild"] = _guildName, ["guildId"] = _guildId },
            ["members"] = members,
            ["guilds"] = _guilds?.DeepClone(),
            ["browse"] = _browseGuildId == null ? null : new JsonObject
            {
                ["guildId"] = _browseGuildId,
                ["loading"] = _browseLoading,
                ["channels"] = _browseChannels?.DeepClone(),
                ["text"] = TextState(_browseGuildId),
            },
            ["home"] = new JsonObject
            {
                ["loading"] = _homeLoading,
                ["voice"] = _homeVoice?.DeepClone(),
            },
            ["focus"] = _focusChannel,
            ["conn"] = _channelId == null || _connState == null ? null : new JsonObject { ["state"] = _connState, ["ping"] = _ping },
            ["notes"] = new JsonObject
            {
                ["allowed"] = NotesAllowed,
                ["list"] = new JsonArray(_notes.Select(n => (JsonNode)n.DeepClone()).ToArray()),
            },
            ["chat"] = new JsonObject
            {
                ["allowed"] = ChatAllowed,
                ["open"] = _chatOpen,
                ["authorizing"] = _chatAuthorizing,
                ["loading"] = _chatLoading,
                ["error"] = _chatError,
                ["unread"] = _chatUnread,
                ["channelId"] = _chatChannel,
                ["messages"] = new JsonArray(_chat.Select(m => (JsonNode)m.DeepClone()).ToArray()),
            },
        };
    }

    private bool ChatAllowed => HasScope(ChatScope);
    private bool NotesAllowed => HasScope("rpc.notifications.read");
    private bool HasScope(string s) => _scope?.Split(' ').Contains(s) == true;

    /// <summary>Grundrechte, alle schon erteilten Zusatzrechte und extra (sonst ginge beim Nachfragen eine Freigabe verloren).</summary>
    private string ScopesWith(string extra)
    {
        var list = new List<string> { "rpc", "rpc.voice.read", "rpc.voice.write", "rpc.notifications.read", "identify" };
        foreach (var s in new[] { ChatScope, extra })
            if ((s == extra || HasScope(s)) && !list.Contains(s)) list.Add(s);
        return "[" + string.Join(",", list.Select(s => "\"" + s + "\"")) + "]";
    }

    /// <summary>Textkanaele eines Servers fuers Widget, in Discords Reihenfolge. Aufruf unter _gate.</summary>
    private JsonArray TextState(string guildId) => new(_text.Values
        .Where(t => t.GuildId == guildId)
        .OrderBy(t => t.Position).ThenBy(t => t.Order)
        .Select(t => (JsonNode)new JsonObject
        {
            ["id"] = t.Id, ["name"] = t.Name, ["news"] = t.News,
            ["last"] = t.Last, ["mention"] = t.Mention, ["own"] = t.Own, ["loaded"] = t.Loaded,
        }).ToArray());

    // ------------------------------------------------------------------ Einrichten

    /// <summary>Erstverbindung: Discord fragt im Client nach Erlaubnis, danach bleibt die Verbindung bestehen.</summary>
    public async Task ConnectAsync(string clientId, string clientSecret)
    {
        _clientId = clientId.Trim();
        _clientSecret = clientSecret.Trim();
        _accessToken = _refreshToken = null;
        if (_clientId.Length == 0 || _clientSecret.Length == 0) throw new InvalidOperationException("Client ID und Client Secret eintragen.");
        if (_clientSecret == _clientId || _clientSecret.All(char.IsDigit))
            throw new InvalidOperationException("Im Feld „Client Secret“ steht die Client ID. Das Secret ist eine ca. 32-stellige Buchstaben-Zahlen-Folge (Developer Portal → OAuth2 → Client Secret → „Reset Secret“).");
        Save();
        ClosePipe();
        await _ipc.ConnectAsync(_clientId, _life.Token);

        await AuthorizeOnPipe();
        await Authenticate();
        Start();
    }

    /// <summary>AUTHORIZE auf der (frischen, noch nicht angemeldeten) Verbindung, dann Code gegen Tokens tauschen.</summary>
    private async Task AuthorizeOnPipe(string scopes = Scopes)
    {
        var auth = await Send("AUTHORIZE", $"{{\"client_id\":\"{_clientId}\",\"scopes\":{scopes}}}", TimeSpan.FromMinutes(3));
        // Bei Ablehnung steht in data.code eine Fehlernummer (Zahl), kein Code-String
        if (auth["evt"]?.GetValue<string>() == "ERROR" || auth["data"]?["code"] is not JsonValue cv || !cv.TryGetValue<string>(out var code))
            throw new InvalidOperationException(ErrorText(auth) ?? "Discord hat keine Freigabe erteilt.");
        await ExchangeToken(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
        });
    }

    public void Disconnect()
    {
        _accessToken = _refreshToken = null;
        _authenticated = false;
        lock (_gate) { _notes.Clear(); _text.Clear(); _homeVoice = null; }
        Save();
        ClosePipe();
        ResetVoice();
        SetStatus("Nicht verbunden");
    }

    // ------------------------------------------------------------------ Befehle aus dem Widget

    public async Task Command(JsonObject req)
    {
        if (!_authenticated) return;
        try
        {
            switch (req["cmd"]?.GetValue<string>())
            {
                case "toggleMute":
                    await Send("SET_VOICE_SETTINGS", $"{{\"mute\":{(!_mute).ToString().ToLowerInvariant()}}}");
                    break;
                case "toggleDeaf":
                    await Send("SET_VOICE_SETTINGS", $"{{\"deaf\":{(!_deaf).ToString().ToLowerInvariant()}}}");
                    break;
                case "leave":
                    await Send("SELECT_VOICE_CHANNEL", "{\"channel_id\":null,\"force\":true}");
                    break;
                case "guilds":
                    await LoadGuilds(req["prefer"]?.GetValue<string>() is { } pg && IsId(pg) ? pg : null);
                    break;
                case "browse" when req["guildId"]?.GetValue<string>() is { } bg:
                    await Browse(bg);
                    break;
                case "join" when req["channelId"]?.GetValue<string>() is { } jc && IsId(jc):
                    // force: auch wechseln, wenn man schon in einem anderen Sprachkanal ist
                    // navigate: Discord zeigt den Kanal auch an (dort sind z. B. laufende Streams einen Klick entfernt)
                    var res = await Send("SELECT_VOICE_CHANNEL", $"{{\"channel_id\":\"{jc}\",\"force\":true,\"navigate\":true,\"timeout\":10}}", TimeSpan.FromSeconds(15));
                    if (res["evt"]?.GetValue<string>() == "ERROR") Log.Write("Discord: Beitreten – " + ErrorText(res));
                    break;
                case "chatOpen":
                    lock (_gate) { _chatOpen = true; _chatUnread = 0; _chatError = null; }
                    RaiseChanged();
                    await SyncChat(force: true);   // beim Oeffnen frisch laden
                    break;
                case "chatClose":
                    lock (_gate) { _chatOpen = false; _chatUnread = 0; }
                    RaiseChanged();
                    break;
                case "chatAuthorize":
                    await AuthorizeChat();
                    break;
                case "home":
                    await LoadHome(req["force"] is JsonValue hf && hf.TryGetValue<bool>(out var hfb) && hfb);
                    break;
                case "openText" when req["channelId"]?.GetValue<string>() is { } tc && IsId(tc):
                    var tg = req["guildId"]?.GetValue<string>() is { } g && IsId(g) ? g : null;
                    lock (_gate) _notes.RemoveAll(n => n["channelId"]?.GetValue<string>() == tc);
                    RaiseChanged();
                    await OpenInDiscord(tc, tg);
                    break;
                case "noteDismiss" when req["id"]?.GetValue<string>() is { } nid:
                    lock (_gate) _notes.RemoveAll(n => n["id"]?.GetValue<string>() == nid);
                    RaiseChanged();
                    break;
                case "notesClear":
                    lock (_gate) _notes.Clear();
                    RaiseChanged();
                    break;
                case "userVolume" when req["userId"]?.GetValue<string>() is { } uid && IsId(uid):
                    var vol = Math.Clamp(req["volume"]?.GetValue<double>() ?? 100, 0, 200);
                    await Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{uid}\",\"volume\":{(int)vol}}}");
                    lock (_gate) if (_members.TryGetValue(uid, out var m)) { RememberVoice(uid, m, (int)vol, null); m["volume"] = (int)vol; }
                    Save();
                    break;
                case "userMute" when req["userId"]?.GetValue<string>() is { } uid2 && IsId(uid2):
                    JsonObject? m2;
                    bool muted;
                    lock (_gate) muted = !(_members.TryGetValue(uid2, out m2) && m2["localMute"]?.GetValue<bool>() == true);
                    await Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{uid2}\",\"mute\":{muted.ToString().ToLowerInvariant()}}}");
                    lock (_gate) if (m2 != null) { RememberVoice(uid2, m2, null, muted); m2["localMute"] = muted; }
                    Save();
                    RaiseChanged();
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Discord-Befehl: " + ex.Message);
        }
    }

    private static bool IsId(string s) => s.Length is > 0 and < 32 && s.All(char.IsDigit);

    /// <summary>
    /// Discord am PC nach vorn holen und dort den Kanal oeffnen. Die Anfrage kommt direkt nach dem Antippen,
    /// darum darf diese App den Vordergrund vergeben (sie hat die letzte Eingabe bekommen).
    /// </summary>
    private async Task OpenInDiscord(string channelId, string? guildId)
    {
        var shown = new TaskCompletionSource<bool>();
        _ui.Post(_ => shown.TrySetResult(ShowDiscordWindow()), null);
        var res = await Send("SELECT_TEXT_CHANNEL", $"{{\"channel_id\":\"{channelId}\",\"timeout\":5}}", TimeSpan.FromSeconds(8));
        var ok = res["evt"]?.GetValue<string>() != "ERROR";
        if (!ok) Log.Write("Discord: Kanal oeffnen – " + ErrorText(res));
        // Fenster nur im Tray oder Kanal nicht gewechselt: ueber den Discord-Link oeffnen
        if (!ok || !await shown.Task)
        {
            _ui.Post(_ =>
            {
                try
                {
                    AllowSetForegroundWindow(-1);
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                        $"discord://-/channels/{guildId ?? "@me"}/{channelId}") { UseShellExecute = true });
                }
                catch (Exception ex) { Log.Write("Discord: Link oeffnen – " + ex.Message); }
            }, null);
        }
    }

    /// <summary>Sichtbares Discord-Fenster nach vorn holen; false, wenn keins da ist (nur im Tray).</summary>
    private static bool ShowDiscordWindow()
    {
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("Discord"))
            {
                using (p)
                {
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (Native.IsIconic(h)) Native.ShowWindow(h, 9);   // SW_RESTORE
                    Native.SetForegroundWindow(h);
                    return true;
                }
            }
        }
        catch (Exception ex) { Log.Write("Discord: Fenster nach vorn – " + ex.Message); }
        return false;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    // ------------------------------------------------------------------ Kanalwahl

    /// <summary>Serverliste holen und merken; null bei Fehler.</summary>
    private async Task<JsonArray?> FetchGuilds()
    {
        var res = await Send("GET_GUILDS", "{}");
        if (res["data"]?["guilds"] is not JsonArray list) { Log.Write("Discord: Serverliste – " + ErrorText(res)); return null; }
        var guilds = new JsonArray(list.OfType<JsonObject>().Select(g => (JsonNode)new JsonObject
        {
            ["id"] = g["id"]?.GetValue<string>(),
            ["name"] = g["name"]?.GetValue<string>(),
            ["icon"] = g["icon_url"]?.GetValue<string>(),
        }).ToArray());
        lock (_gate) _guilds = guilds;
        return guilds;
    }

    private async Task LoadGuilds(string? prefer)
    {
        if (await FetchGuilds() is not { } guilds) return;
        string? first;
        lock (_gate)
        {
            // Zuerst: zuletzt angesehener Server, dann der des aktuellen Sprachkanals, dann der oberste
            // der eigenen Sortierung im Widget (prefer), zuletzt Discords Reihenfolge
            var ids = guilds.Select(g => g?["id"]?.GetValue<string>()).ToList();
            first = _browseGuildId ?? _guildId ?? (prefer != null && ids.Contains(prefer) ? prefer : null) ?? ids.FirstOrDefault();
        }
        RaiseChanged();
        if (first != null) await Browse(first);
    }

    /// <summary>Sprachkanaele eines Servers samt Leuten darin laden.</summary>
    private async Task Browse(string guildId)
    {
        if (!IsId(guildId)) return;
        lock (_gate)
        {
            if (_browseGuildId != guildId) _browseChannels = null;
            _browseGuildId = guildId;
            _browseLoading = true;
        }
        RaiseChanged();
        try
        {
            var res = await Send("GET_CHANNELS", $"{{\"guild_id\":\"{guildId}\"}}");
            var all = (res["data"]?["channels"] as JsonArray ?? []).OfType<JsonObject>().ToList();
            var textTask = LoadText(guildId, all);
            var voice = VoiceIds(all);
            var channels = await VoiceChannels(voice);
            bool current;
            lock (_gate)
            {
                current = _browseGuildId == guildId;
                if (current) { _browseChannels = channels; _browseVoiceIds = voice; }
            }
            if (current) await SyncPresence();
            await textTask;
        }
        finally
        {
            lock (_gate) if (_browseGuildId == guildId) _browseLoading = false;
            RaiseChanged();
        }
    }

    /// <summary>Ids der Sprach- und Stage-Kanaele aus GET_CHANNELS.</summary>
    private static List<string> VoiceIds(IEnumerable<JsonObject> all) => all
        .Where(c => c["type"] is JsonValue t && t.TryGetValue<int>(out var ty) && ty is 2 or 13)
        .Select(c => c["id"] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
        .OfType<string>()
        .ToList();

    /// <summary>Sprachkanaele mit den Leuten darin (GET_CHANNEL je Kanal, parallel, nach Position sortiert).</summary>
    private async Task<JsonArray> VoiceChannels(IEnumerable<string> ids)
    {
        var details = await Task.WhenAll(ids.Select(async id =>
        {
            await _scanLimit.WaitAsync(_life.Token);
            try { return (await Send("GET_CHANNEL", $"{{\"channel_id\":\"{id}\"}}"))["data"] as JsonObject; }
            catch { return null; }
            finally { _scanLimit.Release(); }
        }));
        string? me, myChannel;
        lock (_gate) { me = _user?["id"]?.GetValue<string>(); myChannel = _channelId; }
        return new JsonArray(details.OfType<JsonObject>()
            .Where(c => c["id"] is JsonValue)
            .OrderBy(c => c["position"] is JsonValue p && p.TryGetValue<int>(out var pv) ? pv : 0)
            .Select(c => (JsonNode)new JsonObject
            {
                ["id"] = c["id"]!.GetValue<string>(),
                ["name"] = c["name"]?.GetValue<string>(),
                ["members"] = new JsonArray((c["voice_states"] as JsonArray ?? [])
                    .OfType<JsonObject>()
                    .Select(s => (s["user"] as JsonObject, s["nick"]?.GetValue<string>()))
                    .Where(x => x.Item1 != null)
                    // Discord meldet einen kurz nach dem Verlassen noch im alten Kanal -> selbst nur dort, wo man wirklich ist
                    .Where(x => x.Item1!["id"]?.GetValue<string>() != me || c["id"]?.GetValue<string>() == myChannel)
                    .Select(x => (JsonNode)new JsonObject
                    {
                        ["id"] = x.Item1!["id"]?.GetValue<string>(),
                        ["name"] = x.Item2 ?? x.Item1["global_name"]?.GetValue<string>() ?? x.Item1["username"]?.GetValue<string>(),
                        ["avatar"] = Avatar(x.Item1),
                    }).ToArray()),
            }).ToArray());
    }

    // ------------------------------------------------------------------ Startseite

    /// <summary>
    /// Alle Server nach belegten Sprachkanaelen durchsuchen. RPC meldet Beitritte nur fuer abonnierte Kanaele,
    /// darum fragt das Widget regelmaessig, solange die Startseite sichtbar ist (hoechstens alle 20 s).
    /// </summary>
    private async Task LoadHome(bool force)
    {
        lock (_gate)
        {
            if (_homeLoading || (!force && _homeVoice != null && DateTime.Now - _homeAt < HomeMinInterval)) return;
            _homeLoading = true;
        }
        RaiseChanged();
        try
        {
            if (await FetchGuilds() is not { } guilds) return;
            var found = await Task.WhenAll(guilds.OfType<JsonObject>().Select(async g =>
            {
                var gid = g["id"]?.GetValue<string>();
                if (gid == null || !IsId(gid)) return new List<JsonObject>();
                try
                {
                    var res = await Send("GET_CHANNELS", $"{{\"guild_id\":\"{gid}\"}}");
                    var chans = await VoiceChannels(VoiceIds((res["data"]?["channels"] as JsonArray ?? []).OfType<JsonObject>()));
                    return chans.OfType<JsonObject>()
                        .Where(c => c["members"] is JsonArray m && m.Count > 0)
                        // Kopie: c haengt noch in chans und darf nur in einem JsonArray stecken
                        .Select(c => (JsonObject)c.DeepClone())
                        .Select(c =>
                        {
                            c["guildId"] = gid;
                            c["guild"] = g["name"]?.GetValue<string>();
                            c["guildIcon"] = g["icon"]?.GetValue<string>();
                            return c;
                        }).ToList();
                }
                catch (Exception ex) { Log.Write("Discord: Startseite – " + ex.Message); return new List<JsonObject>(); }
            }));
            var voice = new JsonArray(found.SelectMany(l => l).Select(c => (JsonNode)c).ToArray());
            lock (_gate) { _homeVoice = voice; _homeAt = DateTime.Now; }
        }
        finally
        {
            lock (_gate) _homeLoading = false;
            RaiseChanged();
        }
    }

    // ------------------------------------------------------------------ Textkanaele
    // GET_CHANNELS liefert nur Name und Typ. Die neuesten Nachrichten (fuer "neu" und "@") kommen per
    // GET_CHANNEL; das ist teuer (ca. 0,3 s je Kanal), darum nur beim ersten Ansehen und nach 10 Minuten.
    // Danach halten MESSAGE_CREATE-Abos fuer die Textkanaele des angezeigten Servers den Stand aktuell.

    private async Task LoadText(string guildId, List<JsonObject> all)
    {
        var list = all.Select((c, i) => (c, i))
            .Where(x => x.c["type"] is JsonValue t && t.TryGetValue<int>(out var ty) && ty is 0 or 5)   // Text- und Ankuendigungskanaele
            .ToList();
        List<string> fetch;
        lock (_gate)
        {
            var ids = list.Select(x => x.c["id"]?.GetValue<string>()).OfType<string>().ToHashSet();
            foreach (var gone in _text.Values.Where(t => t.GuildId == guildId && !ids.Contains(t.Id)).Select(t => t.Id).ToList()) _text.Remove(gone);
            foreach (var (c, i) in list)
            {
                if (c["id"]?.GetValue<string>() is not { } id) continue;
                if (!_text.TryGetValue(id, out var t)) _text[id] = t = new TextChannel { Id = id, GuildId = guildId };
                t.Name = c["name"]?.GetValue<string>();
                t.News = c["type"]!.GetValue<int>() == 5;
                t.Order = i;
            }
            var stale = !_textLoaded.TryGetValue(guildId, out var at) || DateTime.UtcNow - at > TimeSpan.FromMinutes(10);
            if (stale && ChatAllowed) _textLoaded[guildId] = DateTime.UtcNow;
            // Alle nach 10 Minuten, dazwischen nur neu dazugekommene Kanaele (CHANNEL_CREATE)
            fetch = !ChatAllowed ? [] : list.Select(x => x.c["id"]?.GetValue<string>()).OfType<string>()
                .Where(id => stale || !_text[id].Loaded).ToList();
        }
        if (fetch.Count > 0)
        {
            using var gate = new SemaphoreSlim(6);   // nicht alle Kanaele auf einmal anfragen
            await Task.WhenAll(fetch.Select(async id =>
            {
                await gate.WaitAsync();
                try
                {
                    var data = (await Send("GET_CHANNEL", $"{{\"channel_id\":\"{id}\"}}"))["data"] as JsonObject;
                    lock (_gate)
                    {
                        if (data == null || !_text.TryGetValue(id, out var t)) return;
                        if (data["position"] is JsonValue p && p.TryGetValue<int>(out var pv)) t.Position = pv;
                        foreach (var m in (data["messages"] as JsonArray ?? []).OfType<JsonObject>()) NoteMessage(t, m);
                        t.Loaded = true;
                    }
                }
                catch (Exception ex) { Log.Write("Discord: Textkanal – " + ex.Message); }
                finally { gate.Release(); }
            }));
            RaiseChanged();
        }
        await SyncTextSubs();
    }

    /// <summary>Neueste Nachricht, Erwaehnung und eigene Nachricht eines Textkanals nachfuehren. Aufruf unter _gate.</summary>
    private void NoteMessage(TextChannel t, JsonObject m)
    {
        if (m["id"]?.GetValue<string>() is not { } id || IsBlocked(m)) return;
        var me = _user?["id"]?.GetValue<string>();
        if (m["author"]?["id"]?.GetValue<string>() == me) { t.Own = MaxId(t.Own, id); return; }
        t.Last = MaxId(t.Last, id);
        if (MentionsMe(m, me)) t.Mention = MaxId(t.Mention, id);
    }

    /// <summary>Nachricht einer blockierten Person (Discord klappt sie zu).</summary>
    internal static bool IsBlocked(JsonObject m) => m["blocked"] is JsonValue b && b.TryGetValue<bool>(out var bv) && bv;

    internal static bool MentionsMe(JsonObject m, string? me) =>
        m["mention_everyone"] is JsonValue e && e.TryGetValue<bool>(out var ev) && ev
        || me != null && (m["mentions"] as JsonArray ?? []).OfType<JsonObject>().Any(u => u["id"]?.GetValue<string>() == me);

    internal static string MaxId(string? a, string b) =>
        a == null || (ulong.TryParse(b, out var bv) && ulong.TryParse(a, out var av) && bv > av) ? b : a;

    /// <summary>MESSAGE_CREATE fuer die Textkanaele des angezeigten Servers abonnieren (nur mit "messages.read").</summary>
    private async Task SyncTextSubs()
    {
        await _subLock.WaitAsync();
        try
        {
            HashSet<string> want;
            lock (_gate)
                want = ChatAllowed && _browseGuildId != null
                    ? _text.Values.Where(t => t.GuildId == _browseGuildId).Select(t => t.Id).ToHashSet()
                    : [];
            foreach (var id in _textSubs.Where(s => !want.Contains(s)).ToList())
            {
                try { await Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: "MESSAGE_CREATE"); } catch { }
                _textSubs.Remove(id);
            }
            foreach (var id in want.Where(s => !_textSubs.Contains(s)).ToList())
            {
                var r = await Send("SUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: "MESSAGE_CREATE");
                if (r["evt"]?.GetValue<string>() == "ERROR") { Log.Write("Discord: Textkanal-Abo – " + ErrorText(r)); break; }
                _textSubs.Add(id);
            }
        }
        catch (Exception ex) { Log.Write("Discord: Textkanal-Abos – " + ex.Message); }
        finally { _subLock.Release(); }
    }

    // ------------------------------------------------------------------ Benachrichtigungen
    // NOTIFICATION_CREATE kommt, wenn Discord benachrichtigen wuerde (Direktnachricht, Erwaehnung).

    /// <summary>Benachrichtigung fuers Widget: Kanal, Titel, Text, Bild. Null, wenn unbrauchbar.</summary>
    internal static JsonObject? MapNote(JsonObject? d)
    {
        string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var channel = S(d?["channel_id"]);
        if (d == null || channel == null || !IsId(channel)) return null;
        var m = d["message"] as JsonObject;
        var guild = S(m?["guild_id"]);
        var body = S(d["body"]) ?? S(m?["content"]) ?? "";
        return new JsonObject
        {
            ["id"] = S(m?["id"]) ?? Guid.NewGuid().ToString("N"),
            ["channelId"] = channel,
            ["guildId"] = guild != null && IsId(guild) ? guild : null,
            ["dm"] = guild == null,
            ["authorId"] = S(m?["author"]?["id"]),
            ["title"] = S(d["title"]) ?? "Discord",
            ["body"] = body.Length > 160 ? body[..160] + " …" : body,
            ["icon"] = S(d["icon_url"]),
            ["time"] = S(m?["timestamp"]) ?? DateTime.UtcNow.ToString("o"),
        };
    }

    /// <summary>Benachrichtigung vorn einreihen (ohne eigene und doppelte). Aufruf unter _gate.</summary>
    private void AddNote(JsonObject? data)
    {
        if (MapNote(data) is not { } n) return;
        if (n["authorId"]?.GetValue<string>() is { } a && a == _user?["id"]?.GetValue<string>()) return;
        if (n["channelId"]?.GetValue<string>() == _focusChannel) return;   // steht gerade offen in Discord
        var id = n["id"]!.GetValue<string>();
        _notes.RemoveAll(x => x["id"]?.GetValue<string>() == id);
        _notes.Insert(0, n);
        if (_notes.Count > MaxNotes) _notes.RemoveRange(MaxNotes, _notes.Count - MaxNotes);
        RaiseChanged();
        if (n["guildId"]?.GetValue<string>() is { } gid) _ = ResolveNoteNames(n, n["channelId"]!.GetValue<string>(), gid);
    }

    /// <summary>Kanal- und Servername einer Erwaehnung nachladen (zum Erkennen im Discord-Fenstertitel).</summary>
    private async Task ResolveNoteNames(JsonObject note, string channelId, string guildId)
    {
        try
        {
            string? ch, guild;
            lock (_gate)
            {
                ch = _text.TryGetValue(channelId, out var t) ? t.Name : null;
                guild = GuildName(guildId);
            }
            ch ??= (await Send("GET_CHANNEL", $"{{\"channel_id\":\"{channelId}\"}}"))["data"]?["name"]?.GetValue<string>();
            guild ??= (await Send("GET_GUILD", $"{{\"guild_id\":\"{guildId}\",\"timeout\":5}}"))["data"]?["name"]?.GetValue<string>();
            lock (_gate) { note["channelName"] = ch; note["guildName"] = guild; }
        }
        catch (Exception ex) { Log.Write("Discord: Name zur Erwaehnung – " + ex.Message); }
    }

    /// <summary>Servername aus der geladenen Serverliste. Aufruf unter _gate.</summary>
    private string? GuildName(string guildId) =>
        _guilds?.OfType<JsonObject>().FirstOrDefault(g => g["id"]?.GetValue<string>() == guildId)?["name"]?.GetValue<string>()
        ?? (guildId == _guildId ? _guildName : null);

    // ------------------------------------------------------------------ Gelesen in Discord
    // RPC meldet nicht, was man in Discord gelesen hat. Der Fenstertitel nennt aber den offenen Chat:
    // "@Name - Discord" (Direktnachricht) bzw. "Kanal | Server - Discord". Steht Discord damit im
    // Vordergrund, gilt dieser Chat als gelesen: Hinweise dazu verschwinden, der Textkanal verliert "neu".

    /// <summary>Fenstertitel von Discord zerlegen: Direktnachricht (Name) oder Kanal und Server.</summary>
    internal static (string? Dm, string? Channel, string? Guild) ParseTitle(string title)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(title.Trim(), @"^(\(\d+\+?\)|•)\s*", "");   // Zaehler/Punkt vorn
        if (!t.EndsWith(" - Discord", StringComparison.Ordinal)) return (null, null, null);
        t = t[..^" - Discord".Length].Trim();
        if (t.StartsWith('@')) return (t[1..].Trim(), null, null);
        var bar = t.IndexOf(" | ", StringComparison.Ordinal);
        if (bar <= 0) return (null, null, null);
        return (null, t[..bar].Trim().TrimStart('#').Trim(), t[(bar + 3)..].Trim());
    }

    private void CheckFocus()
    {
        try
        {
            if (!_authenticated) return;
            lock (_gate) if (_notes.Count == 0 && _text.Count == 0 && _focusChannel == null) return;   // nichts zu pruefen
            var h = Native.GetForegroundWindow();
            string? channel = null;
            if (h != IntPtr.Zero && Native.GetWindowThreadProcessId(h, out var pid) != 0)
            {
                if (pid != _fgPid)
                {
                    _fgPid = pid;
                    try { using var p = System.Diagnostics.Process.GetProcessById((int)pid); _fgIsDiscord = p.ProcessName.Equals("Discord", StringComparison.OrdinalIgnoreCase); }
                    catch { _fgIsDiscord = false; }
                }
                if (_fgIsDiscord)
                {
                    var sb = new StringBuilder(512);
                    Native.GetWindowText(h, sb, sb.Capacity);
                    var (dm, ch, guild) = ParseTitle(sb.ToString());
                    lock (_gate) channel = FindChannel(dm, ch, guild);
                }
            }
            bool changed;
            lock (_gate)
            {
                changed = channel != _focusChannel;
                _focusChannel = channel;
                if (channel != null) changed |= _notes.RemoveAll(n => n["channelId"]?.GetValue<string>() == channel) > 0;
            }
            if (changed) RaiseChanged();
        }
        catch (Exception ex) { Log.Write("Discord: Vordergrund pruefen – " + ex.Message); }
    }

    /// <summary>Kanal-ID zum Fenstertitel: aus den Hinweisen und den geladenen Textkanaelen. Aufruf unter _gate.</summary>
    private string? FindChannel(string? dm, string? ch, string? guild)
    {
        static bool Same(string? a, string? b) => a != null && b != null && string.Equals(a.Trim().TrimStart('#'), b.Trim().TrimStart('#'), StringComparison.CurrentCultureIgnoreCase);
        if (dm != null)
            return _notes.FirstOrDefault(n => n["dm"]?.GetValue<bool>() == true && Same(n["title"]?.GetValue<string>(), dm))?["channelId"]?.GetValue<string>();
        if (ch == null) return null;
        return _notes.FirstOrDefault(n => Same(n["channelName"]?.GetValue<string>(), ch) && Same(n["guildName"]?.GetValue<string>(), guild))?["channelId"]?.GetValue<string>()
            ?? _text.Values.FirstOrDefault(t => Same(t.Name, ch) && Same(GuildName(t.GuildId), guild))?.Id;
    }

    // ------------------------------------------------------------------ Live-Belegung der Kanaele
    // Beitreten/Verlassen (VOICE_STATE_CREATE/DELETE) wird fuer alle Sprachkanaele des angezeigten
    // Servers und den eigenen Kanal abonniert. Die Ereignisse sagen nicht, welcher Kanal gemeint ist –
    // darum wird danach kurz verzoegert neu geladen (mehrere Ereignisse auf einmal = ein Abruf).

    private static readonly string[] PresenceEvents = ["VOICE_STATE_CREATE", "VOICE_STATE_DELETE"];
    private readonly HashSet<string> _presenceSubs = new();
    private readonly SemaphoreSlim _subLock = new(1, 1);
    private List<string> _browseVoiceIds = new();
    private bool _refreshPending, _presenceWarned;

    private async Task SyncPresence()
    {
        await _subLock.WaitAsync();
        try
        {
            HashSet<string> want;
            lock (_gate)
            {
                want = new HashSet<string>(_browseVoiceIds);
                if (_channelId != null) want.Add(_channelId);
            }
            foreach (var id in _presenceSubs.Where(s => !want.Contains(s)).ToList())
            {
                foreach (var evt in PresenceEvents)
                    try { await Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: evt); } catch { }
                _presenceSubs.Remove(id);
            }
            foreach (var id in want.Where(s => !_presenceSubs.Contains(s)).ToList())
            {
                foreach (var evt in PresenceEvents)
                {
                    var r = await Send("SUBSCRIBE", $"{{\"channel_id\":\"{id}\"}}", evt: evt);
                    if (r["evt"]?.GetValue<string>() == "ERROR" && !_presenceWarned)
                    {
                        _presenceWarned = true;
                        Log.Write("Discord: Live-Belegung – " + ErrorText(r));
                    }
                }
                _presenceSubs.Add(id);
            }
        }
        catch (Exception ex) { Log.Write("Discord: Live-Belegung – " + ex.Message); }
        finally { _subLock.Release(); }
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
                await Task.Delay(350, _life.Token);
                _refreshPending = false;
                if (!_authenticated) return;
                string? ch, bg;
                lock (_gate) { ch = _channelId; bg = _browseGuildId; }
                if (ch != null && (await Send("GET_CHANNEL", $"{{\"channel_id\":\"{ch}\"}}"))["data"] is JsonObject data)
                {
                    lock (_gate)
                    {
                        if (_channelId == ch && data["voice_states"] is JsonArray states)
                        {
                            _members.Clear();
                            foreach (var s in states.OfType<JsonObject>()) UpsertMember(s);
                            _speaking.IntersectWith(_members.Keys);
                        }
                    }
                    RaiseChanged();
                }
                if (bg != null) await Browse(bg);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { _refreshPending = false; Log.Write("Discord: Aktualisieren – " + ex.Message); }
        });
    }

    // ------------------------------------------------------------------ Text-Chat des Sprachkanals
    // Sprachkanaele haben einen eigenen Text-Chat (gleiche Kanal-ID). Mit "messages.read" liefert
    // GET_CHANNEL die letzten Nachrichten, MESSAGE_CREATE/UPDATE/DELETE halten sie aktuell.

    /// <summary>Nachrichten-Abo auf den aktuellen Sprachkanal ausrichten (und bei Bedarf neu laden).</summary>
    private async Task SyncChat(bool force = false)
    {
        await _chatLock.WaitAsync();
        try
        {
            string? want, have;
            lock (_gate) { want = _authenticated && ChatAllowed ? _channelId : null; have = _chatChannel; }
            if (want == have && !force) return;
            if (have != null && have != want)
            {
                foreach (var evt in MessageEvents)
                    try { await Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{have}\"}}", evt: evt); } catch { }
            }
            lock (_gate)
            {
                if (have != want) { _chat.Clear(); _chatUnread = 0; }
                _chatChannel = want;
                _chatLoading = want != null;
                _chatError = null;
            }
            RaiseChanged();
            if (want == null) return;

            if (have != want)
            {
                foreach (var evt in MessageEvents)
                {
                    var r = await Send("SUBSCRIBE", $"{{\"channel_id\":\"{want}\"}}", evt: evt);
                    if (r["evt"]?.GetValue<string>() == "ERROR") Log.Write($"Discord: Chat-Abo {evt} – " + ErrorText(r));
                }
            }
            var res = await Send("GET_CHANNEL", $"{{\"channel_id\":\"{want}\"}}");
            var list = res["data"]?["messages"] as JsonArray;
            lock (_gate)
            {
                if (_chatChannel != want) return;
                if (res["evt"]?.GetValue<string>() == "ERROR") _chatError = ErrorText(res) ?? "Nachrichten konnten nicht geladen werden.";
                // Mit den inzwischen per Ereignis gekommenen Nachrichten zusammenfuehren
                foreach (var m in (list ?? []).OfType<JsonObject>()) UpsertMessage(m);
            }
            if (list == null) Log.Write("Discord: Chat – keine Nachrichten in der Antwort (" + (ErrorText(res) ?? "ohne Fehlermeldung") + ")");
        }
        catch (Exception ex)
        {
            lock (_gate) _chatError = "Chat: " + ex.Message;
            Log.Write("Discord: Chat – " + ex.Message);
        }
        finally
        {
            lock (_gate) _chatLoading = false;
            _chatLock.Release();
            RaiseChanged();
        }
    }

    /// <summary>Zusaetzliche Freigabe "Nachrichten lesen" in Discord einholen (Dialog im Discord-Client).</summary>
    private async Task AuthorizeChat()
    {
        lock (_gate) { _chatAuthorizing = true; _chatError = null; }
        RaiseChanged();
        var err = await AuthorizeExtra(ChatScope, "Discord hat das Lesen von Nachrichten nicht freigegeben.");
        lock (_gate) { _chatAuthorizing = false; _chatError = err; }
        RaiseChanged();
    }


    /// <summary>Recht scope zusaetzlich einholen (Dialog im Discord-Client). Fehlertext oder null.</summary>
    private async Task<string?> AuthorizeExtra(string scope, string denied)
    {
        _reauth = true;
        try
        {
            // AUTHORIZE geht nur auf einer frischen, noch nicht angemeldeten Verbindung
            _authenticated = false;
            ClosePipe();
            await _ipc.ConnectAsync(_clientId, _life.Token);
            await AuthorizeOnPipe(ScopesWith(scope));
            if (!HasScope(scope)) throw new InvalidOperationException(denied);
            await Authenticate();
            return null;
        }
        catch (Exception ex)
        {
            Log.Write($"Discord: Freigabe {scope} – " + ex.Message);
            // Gleich mit dem bisherigen Token wieder anmelden (noch unter _reauth). Sonst haelt die
            // Verbindungsschleife die geschlossene Leitung fuer "Discord laeuft nicht" und wartet 10 s.
            _authenticated = false;
            ClosePipe();
            try
            {
                await _ipc.ConnectAsync(_clientId, _life.Token);
                await Authenticate();
            }
            catch (Exception rex)
            {
                Log.Write("Discord: Wiederanmelden nach Freigabe – " + rex.Message);
                _authenticated = false;
                ClosePipe();
            }
            return ex.Message;
        }
        finally
        {
            _reauth = false;
        }
    }

    /// <summary>Nachricht einfuegen oder ersetzen (sortiert nach ID = Zeit). Aufruf unter _gate.</summary>
    private bool UpsertMessage(JsonObject raw)
    {
        var m = MapMessage(raw);
        if (m == null) return false;
        var id = m["id"]!.GetValue<string>();
        var i = _chat.FindIndex(x => x["id"]!.GetValue<string>() == id);
        if (i >= 0) { _chat[i] = m; return false; }
        var key = ulong.TryParse(id, out var k) ? k : 0;
        var at = _chat.FindLastIndex(x => (ulong.TryParse(x["id"]!.GetValue<string>(), out var xk) ? xk : 0) < key) + 1;
        _chat.Insert(at, m);
        if (_chat.Count > MaxMessages) _chat.RemoveRange(0, _chat.Count - MaxMessages);
        return true;
    }

    private static readonly System.Text.RegularExpressions.Regex MentionRx = new(@"<@!?(\d+)>|<@&(\d+)>|<#(\d+)>");
    private static readonly string[] ImageExt = [".png", ".jpg", ".jpeg", ".gif", ".webp"];

    /// <summary>Nachricht fuers Widget: Autor, Zeit, Text, Bilder, Dateinamen.</summary>
    private static JsonObject? MapMessage(JsonObject m)
    {
        var id = m["id"]?.GetValue<string>();
        if (id == null) return null;
        string? S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
        var a = m["author"] as JsonObject;

        // Erwaehnungen lesbar machen (Namen kommen in "mentions" mit)
        var names = new Dictionary<string, string>();
        foreach (var u in (m["mentions"] as JsonArray ?? []).OfType<JsonObject>())
            if (S(u["id"]) is { } uid) names[uid] = S(u["global_name"]) ?? S(u["username"]) ?? "Unbekannt";
        var text = MentionRx.Replace(S(m["content"]) ?? "", x =>
            x.Groups[1].Success ? "@" + names.GetValueOrDefault(x.Groups[1].Value, "Unbekannt")
            : x.Groups[2].Success ? "@Rolle" : "#Kanal");

        var images = new JsonArray();
        var files = new JsonArray();
        foreach (var at in (m["attachments"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var name = S(at["filename"]) ?? "Datei";
            var url = S(at["proxy_url"]) ?? S(at["url"]);
            var isImg = (S(at["content_type"])?.StartsWith("image/") ?? false) || ImageExt.Any(e => name.EndsWith(e, StringComparison.OrdinalIgnoreCase));
            if (isImg && url != null) images.Add(url);
            else files.Add(name);
        }
        var embeds = new JsonArray();
        foreach (var e in (m["embeds"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var type = S(e["type"]);
            var pic = S(e["image"]?["proxy_url"]) ?? S(e["image"]?["url"]) ?? S(e["thumbnail"]?["proxy_url"]) ?? S(e["thumbnail"]?["url"]);
            if (type is "image" or "gifv") { if (pic != null) images.Add(pic); continue; }
            var title = S(e["title"]);
            var desc = S(e["description"]);
            if (title != null || desc != null)
                embeds.Add(new JsonObject { ["title"] = title, ["text"] = desc?.Length > 400 ? desc[..400] + " …" : desc });
        }
        return new JsonObject
        {
            ["id"] = id,
            ["author"] = S(m["nick"]) ?? S(a?["global_name"]) ?? S(a?["username"]) ?? "Unbekannt",
            ["authorId"] = S(a?["id"]),
            ["color"] = S(m["author_color"]),
            ["avatar"] = a == null ? null : Avatar(a),
            ["time"] = S(m["timestamp"]),
            ["edited"] = S(m["edited_timestamp"]) != null,
            ["text"] = text,
            ["images"] = images,
            ["files"] = files,
            ["embeds"] = embeds,
            // Discords eigene Zerlegung (Formatierung, Erwaehnungen mit Namen, Emojis); "text" bleibt als Rueckfall
            ["parsed"] = m["content_parsed"] is JsonArray parsed ? parsed.DeepClone() : null,
            ["blocked"] = IsBlocked(m),
        };
    }

    // ------------------------------------------------------------------ Verbindungsschleife

    private void Start()
    {
        if (_running) return;
        _running = true;
        _ = Task.Run(RunLoop);
    }

    private async Task RunLoop()
    {
        while (!_life.IsCancellationRequested && _refreshToken != null)
        {
            try
            {
                if (_reauth) { await Task.Delay(1000, _life.Token); continue; }   // Freigabe-Dialog laeuft
                if (!_authenticated)
                {
                    if (!_ipc.IsConnected) await _ipc.ConnectAsync(_clientId, _life.Token);
                    if (DateTime.UtcNow > _expiresAt - TimeSpan.FromMinutes(5)) await RefreshToken();
                    await Authenticate();
                }
                await Task.Delay(5000, _life.Token);
                if (!_reauth && !_ipc.IsConnected) throw new IOException("Discord getrennt");
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _authenticated = false;
                ClosePipe();
                ResetVoice();
                SetStatus(ex is FileNotFoundException or TimeoutException or IOException ? "Discord läuft nicht" : "Fehler: " + ex.Message);
                try { await Task.Delay(10_000, _life.Token); } catch { break; }
            }
        }
        _running = false;
    }

    private async Task Authenticate()
    {
        var res = await Send("AUTHENTICATE", $"{{\"access_token\":\"{_accessToken}\"}}");
        if (res["evt"]?.GetValue<string>() == "ERROR")
        {
            // Token abgelaufen -> einmal erneuern und nochmal
            await RefreshToken();
            res = await Send("AUTHENTICATE", $"{{\"access_token\":\"{_accessToken}\"}}");
            if (res["evt"]?.GetValue<string>() == "ERROR") throw new InvalidOperationException(ErrorText(res) ?? "Anmeldung abgelehnt");
        }
        var u = res["data"]?["user"] as JsonObject;
        _user = u == null ? null : new JsonObject
        {
            ["id"] = u["id"]?.GetValue<string>(),
            ["name"] = u["global_name"]?.GetValue<string>() ?? u["username"]?.GetValue<string>(),
            ["avatar"] = Avatar(u),
        };
        _authenticated = true;
        SetStatus("Verbunden");

        await Send("SUBSCRIBE", "{}", evt: "VOICE_CHANNEL_SELECT");
        await Send("SUBSCRIBE", "{}", evt: "VOICE_SETTINGS_UPDATE");
        // Ping/Zustand der Sprachverbindung, neue Server und Kanaele (ohne Argumente, nur Meldung)
        foreach (var evt in new[] { "VOICE_CONNECTION_STATUS", "GUILD_CREATE", "CHANNEL_CREATE" })
        {
            var r = await Send("SUBSCRIBE", "{}", evt: evt);
            if (r["evt"]?.GetValue<string>() == "ERROR") Log.Write($"Discord: Abo {evt} – " + ErrorText(r));
        }
        if (NotesAllowed)
        {
            var nr = await Send("SUBSCRIBE", "{}", evt: "NOTIFICATION_CREATE");
            if (nr["evt"]?.GetValue<string>() == "ERROR") Log.Write("Discord: Benachrichtigungen – " + ErrorText(nr));
        }
        var vs = await Send("GET_VOICE_SETTINGS", "{}");
        ApplyVoiceSettings(vs["data"] as JsonObject);
        var sel = await Send("GET_SELECTED_VOICE_CHANNEL", "{}");
        await SwitchChannel(sel["data"] as JsonObject);
    }

    private async Task SwitchChannel(JsonObject? channel)
    {
        var newId = channel?["id"]?.GetValue<string>();
        if (_channelId != null && _channelId != newId)
        {
            foreach (var evt in ChannelEvents)
                try { await Send("UNSUBSCRIBE", $"{{\"channel_id\":\"{_channelId}\"}}", evt: evt); } catch { }
        }
        lock (_gate)
        {
            _members.Clear();
            _speaking.Clear();
            _channelId = newId;
            _channelName = channel?["name"]?.GetValue<string>();
            _guildName = null;
            _guildId = channel?["guild_id"]?.GetValue<string>();
            if (channel?["voice_states"] is JsonArray states)
                foreach (var s in states.OfType<JsonObject>()) UpsertMember(s);
        }
        if (newId != null)
        {
            foreach (var evt in ChannelEvents)
                await Send("SUBSCRIBE", $"{{\"channel_id\":\"{newId}\"}}", evt: evt);
            if (channel?["guild_id"]?.GetValue<string>() is { } gid)
            {
                try
                {
                    var g = await Send("GET_GUILD", $"{{\"guild_id\":\"{gid}\",\"timeout\":5}}");
                    lock (_gate) _guildName = g["data"]?["name"]?.GetValue<string>();
                }
                catch { }
            }
        }
        await SyncPresence();   // Beitreten/Verlassen im eigenen Kanal
        RaiseChanged();
        await SyncChat();       // Text-Chat folgt dem Sprachkanal
    }

    // Nur fuer den eigenen Kanal; Beitreten/Verlassen laufen ueber PresenceEvents (SyncPresence)
    private static readonly string[] ChannelEvents = ["VOICE_STATE_UPDATE", "SPEAKING_START", "SPEAKING_STOP"];

    private void OnEvent(string evt, JsonObject? data)
    {
        lock (_gate) OnEventLocked(evt, data);
    }

    private void OnEventLocked(string evt, JsonObject? data)
    {
        switch (evt)
        {
            case "VOICE_CHANNEL_SELECT":
                var id = data?["channel_id"]?.GetValue<string>();
                _ = Task.Run(async () =>
                {
                    try
                    {
                        JsonObject? ch = null;
                        if (id != null) ch = (await Send("GET_CHANNEL", $"{{\"channel_id\":\"{id}\"}}"))["data"] as JsonObject;
                        await SwitchChannel(ch);
                        // Kanalliste aktuell halten (man selbst ist jetzt woanders)
                        string? bg;
                        lock (_gate) bg = _browseGuildId;
                        if (bg != null)
                        {
                            await Browse(bg);
                            // Discord aktualisiert die Kanal-Belegung leicht verzoegert -> kurz danach nochmal
                            await Task.Delay(1500, _life.Token);
                            lock (_gate) bg = _browseGuildId;
                            if (bg != null && _authenticated) await Browse(bg);
                        }
                        // Startseite: man selbst ist jetzt in einem anderen Kanal
                        bool home;
                        lock (_gate) home = _homeVoice != null;
                        if (home && _authenticated) { await Task.Delay(1500, _life.Token); await LoadHome(force: true); }
                    }
                    catch (Exception ex) { Log.Write("Discord: Kanalwechsel – " + ex.Message); }
                });
                break;
            case "VOICE_SETTINGS_UPDATE":
                ApplyVoiceSettings(data);
                RaiseChanged();
                break;
            case "VOICE_STATE_UPDATE":
                // kommt nur aus dem eigenen Kanal (Stumm/Taub der Teilnehmer)
                if (data != null) UpsertMember(data);
                RaiseChanged();
                break;
            case "VOICE_STATE_CREATE":
                // Jemand ist irgendwo beigetreten (eigener oder ein angezeigter Kanal) -> neu laden
                ScheduleRefresh();
                break;
            case "VOICE_STATE_DELETE":
                if (data?["user"]?["id"]?.GetValue<string>() is { } uid) { _members.Remove(uid); _speaking.Remove(uid); }
                RaiseChanged();
                ScheduleRefresh();
                break;
            case "NOTIFICATION_CREATE":
                AddNote(data);
                break;
            case "VOICE_CONNECTION_STATUS":
            {
                var st = data?["state"]?.GetValue<string>();
                var ping = data?["average_ping"] is JsonValue pv && pv.TryGetValue<double>(out var pd) ? (int)Math.Round(pd) : 0;
                // Nur bei spuerbarer Aenderung neu zeichnen (das Ereignis kommt alle paar Sekunden)
                if (st != _connState || Math.Abs(ping - _ping) >= 5) { _connState = st; _ping = ping; RaiseChanged(); }
                break;
            }
            case "GUILD_CREATE":
                // Neuem Server beigetreten: Serverliste neu laden, falls sie schon da ist
                if (_guilds != null) _ = Task.Run(async () => { try { await LoadGuilds(null); } catch (Exception ex) { Log.Write("Discord: Serverliste – " + ex.Message); } });
                break;
            case "CHANNEL_CREATE":
                // Neuer Kanal (Direktnachrichten ausgenommen): angezeigten Server neu laden
                if (data?["type"] is JsonValue ct && ct.TryGetValue<int>(out var cty) && cty is 0 or 2 or 5 or 13 && _browseGuildId != null) ScheduleRefresh();
                break;
            case "MESSAGE_CREATE" when (data?["channel_id"]?.GetValue<string>() is { } tid && _text.TryGetValue(tid, out var tch) && data["message"] is JsonObject tmsg):
                // Neue Nachricht in einem Textkanal des angezeigten Servers
                NoteMessage(tch, tmsg);
                RaiseChanged();
                break;
            case "MESSAGE_CREATE":
            case "MESSAGE_UPDATE":
                if (data?["channel_id"]?.GetValue<string>() is { } mc && mc == _chatChannel && data["message"] is JsonObject msg)
                {
                    var added = UpsertMessage(msg);
                    // Ungelesen zaehlen, solange der Chat zu ist (eigene Nachrichten nicht)
                    if (added && evt == "MESSAGE_CREATE" && !_chatOpen && !IsBlocked(msg) && msg["author"]?["id"]?.GetValue<string>() != _user?["id"]?.GetValue<string>())
                        _chatUnread++;
                    RaiseChanged();
                }
                break;
            case "MESSAGE_DELETE":
                if (data?["channel_id"]?.GetValue<string>() is { } dc && dc == _chatChannel && data["message"]?["id"]?.GetValue<string>() is { } mid)
                {
                    _chat.RemoveAll(x => x["id"]!.GetValue<string>() == mid);
                    RaiseChanged();
                }
                break;
            case "SPEAKING_START":
                if (data?["user_id"]?.GetValue<string>() is { } s1 && _speaking.Add(s1)) RaiseChanged();
                break;
            case "SPEAKING_STOP":
                if (data?["user_id"]?.GetValue<string>() is { } s2 && _speaking.Remove(s2)) RaiseChanged();
                break;
        }
    }

    private void ApplyVoiceSettings(JsonObject? d)
    {
        if (d == null) return;
        if (d["mute"] is JsonValue m && m.TryGetValue<bool>(out var mv)) _mute = mv;
        if (d["deaf"] is JsonValue f && f.TryGetValue<bool>(out var fv)) _deaf = fv;
    }

    /// <summary>Im Widget gesetzten Wert merken, beim ersten Mal auch den Stand davor. Aufruf unter _gate.</summary>
    private void RememberVoice(string uid, JsonObject member, int? volume, bool? mute)
    {
        if (_voicePrefs[uid] is not JsonObject p)
        {
            _voicePrefs[uid] = p = new JsonObject
            {
                ["beforeVolume"] = member["volume"]?.GetValue<int>() ?? 100,
                ["beforeMute"] = member["localMute"]?.GetValue<bool>() == true,
            };
        }
        p["volume"] = volume ?? member["volume"]?.GetValue<int>() ?? 100;
        p["mute"] = mute ?? member["localMute"]?.GetValue<bool>() == true;
        _prefChecked.Add(uid);
    }

    /// <summary>
    /// Was beim ersten Wiedersehen einer Person (je Verbindung) zu tun ist: nichts (Discord hat noch den
    /// Wert aus dem Widget), neu setzen (Discord ist auf den Stand davor zurueckgefallen) oder vergessen
    /// (in Discord selbst geaendert, das gilt dann).
    /// </summary>
    internal enum PrefAction { None, Apply, Forget }

    internal static PrefAction CheckVoicePref(JsonObject pref, int volume, bool mute)
    {
        int I(string k, int d) => pref[k] is JsonValue v && v.TryGetValue<int>(out var i) ? i : d;
        bool B(string k) => pref[k] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        if (volume == I("volume", 100) && mute == B("mute")) return PrefAction.None;
        if (volume == I("beforeVolume", 100) && mute == B("beforeMute")) return PrefAction.Apply;
        return PrefAction.Forget;
    }

    /// <summary>Gemerkte Werte fuer eine Person pruefen und bei Bedarf neu setzen. Aufruf unter _gate.</summary>
    private void ApplyVoicePref(string id, JsonObject member)
    {
        if (member["self"]?.GetValue<bool>() == true || !_prefChecked.Add(id) || _voicePrefs[id] is not JsonObject pref) return;
        var vol = member["volume"]?.GetValue<int>() ?? 100;
        var mute = member["localMute"]?.GetValue<bool>() == true;
        switch (CheckVoicePref(pref, vol, mute))
        {
            case PrefAction.Forget:
                _voicePrefs.Remove(id);
                _ = Task.Run(Save);
                break;
            case PrefAction.Apply:
                var v = pref["volume"]!.GetValue<int>();
                var m = pref["mute"]!.GetValue<bool>();
                member["volume"] = v;
                member["localMute"] = m;
                _ = Task.Run(async () =>
                {
                    try { await Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{id}\",\"volume\":{v},\"mute\":{m.ToString().ToLowerInvariant()}}}"); }
                    catch (Exception ex) { Log.Write("Discord: Lautstaerke wiederherstellen – " + ex.Message); }
                });
                break;
        }
    }

    private void UpsertMember(JsonObject s)
    {
        var u = s["user"] as JsonObject;
        var id = u?["id"]?.GetValue<string>();
        if (id == null) return;
        var vs = s["voice_state"] as JsonObject;
        bool B(JsonNode? n) => n is JsonValue v && v.TryGetValue<bool>(out var b) && b;
        _members[id] = new JsonObject
        {
            ["id"] = id,
            ["name"] = s["nick"]?.GetValue<string>() ?? u!["global_name"]?.GetValue<string>() ?? u!["username"]?.GetValue<string>(),
            ["avatar"] = Avatar(u!),
            ["mute"] = B(vs?["mute"]) || B(vs?["self_mute"]) || B(vs?["suppress"]),
            ["deaf"] = B(vs?["deaf"]) || B(vs?["self_deaf"]),
            ["volume"] = s["volume"] is JsonValue vv && vv.TryGetValue<double>(out var vol) ? (int)Math.Round(vol) : 100,
            ["localMute"] = B(s["mute"]),
            ["self"] = id == _user?["id"]?.GetValue<string>(),
        };
        ApplyVoicePref(id, _members[id]);
    }

    private static string? Avatar(JsonObject u)
    {
        var id = u["id"]?.GetValue<string>();
        var av = u["avatar"]?.GetValue<string>();
        if (id == null) return null;
        if (av != null) return $"https://cdn.discordapp.com/avatars/{id}/{av}.png?size=128";
        // Standard-Avatar
        var idx = ulong.TryParse(id, out var n) ? (n >> 22) % 6 : 0;
        return $"https://cdn.discordapp.com/embed/avatars/{idx}.png";
    }

    private void ResetVoice()
    {
        lock (_gate)
        {
            _channelId = _channelName = _guildName = _guildId = null;
            _guilds = null;
            _browseGuildId = null;
            _browseChannels = null;
            _browseLoading = false;
            _members.Clear();
            _speaking.Clear();
            _chat.Clear();
            _chatChannel = null;
            _chatUnread = 0;
            _chatLoading = false;
            _textLoaded.Clear();   // waehrend der Trennung verpasste Nachrichten beim naechsten Ansehen nachholen
        }
        RaiseChanged();
    }

    private void SetStatus(string s)
    {
        _status = s;
        RaiseChanged();
    }

    private void RaiseChanged() => _ui.Post(_ => Changed?.Invoke(), null);

    // ------------------------------------------------------------------ IPC

    private void ClosePipe()
    {
        _ipc.Close();
        _presenceSubs.Clear();   // Abos gelten nur fuer die jeweilige Verbindung
        lock (_gate) { _prefChecked.Clear(); _connState = null; }   // nach neuer Verbindung gemerkte Lautstaerken pruefen
        _textSubs.Clear();
        lock (_gate) _chatChannel = null;
    }

    private Task<JsonObject> Send(string cmd, string args, TimeSpan? timeout = null, string? evt = null) =>
        _ipc.Send(cmd, args, timeout, evt);

    private static string? ErrorText(JsonObject? res) => DiscordIpc.ErrorText(res);

    // ------------------------------------------------------------------ OAuth

    private async Task RefreshToken()
    {
        if (_refreshToken == null) throw new InvalidOperationException("Nicht eingerichtet");
        await ExchangeToken(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = _refreshToken,
        });
    }

    private async Task ExchangeToken(Dictionary<string, string> form)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://discord.com/api/oauth2/token")
        {
            Content = new FormUrlEncodedContent(form),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_clientId}:{_clientSecret}")));
        using var res = await Http.SendAsync(req);
        var body = await res.Content.ReadAsStringAsync();
        var j = JsonNode.Parse(body) as JsonObject;
        if (!res.IsSuccessStatusCode || j?["access_token"] == null)
        {
            var err = j?["error_description"]?.ToString() ?? j?["error"]?.ToString() ?? res.StatusCode.ToString();
            if (form["grant_type"] == "refresh_token") { _refreshToken = null; Save(); }
            if (err == "invalid_client") err = "Client ID oder Client Secret falsch (Secret evtl. neu erzeugen und erneut eintragen).";
            throw new InvalidOperationException("Discord-Anmeldung: " + err);
        }
        _accessToken = j["access_token"]!.GetValue<string>();
        _refreshToken = j["refresh_token"]?.GetValue<string>() ?? _refreshToken;
        _expiresAt = DateTime.UtcNow.AddSeconds(j["expires_in"]?.GetValue<int>() ?? 604800);
        if (j["scope"] is JsonValue sc && sc.TryGetValue<string>(out var scope)) _scope = scope;
        Save();
    }

    // ------------------------------------------------------------------ Speicher

    private void Load()
    {
        try
        {
            if (SecureStore.ReadFile(StoreFile) is not { } text || JsonNode.Parse(text) is not JsonObject o) return;
            _clientId = o["clientId"]?.GetValue<string>();
            _clientSecret = o["clientSecret"]?.GetValue<string>();
            _accessToken = o["accessToken"]?.GetValue<string>();
            _refreshToken = o["refreshToken"]?.GetValue<string>();
            _expiresAt = o["expiresAt"]?.GetValue<DateTime>() ?? DateTime.MinValue;
            _scope = o["scope"]?.GetValue<string>();
            if (o["voicePrefs"] is JsonObject vp) _voicePrefs = (JsonObject)vp.DeepClone();
        }
        catch (Exception ex) { Log.Write("discord.json fehlerhaft: " + ex.Message); }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            var o = new JsonObject
            {
                ["clientId"] = _clientId,
                ["clientSecret"] = _clientSecret,
                ["accessToken"] = _accessToken,
                ["refreshToken"] = _refreshToken,
                ["expiresAt"] = _expiresAt,
                ["scope"] = _scope,
            };
            lock (_gate) o["voicePrefs"] = _voicePrefs.DeepClone();
            lock (_saveLock) SecureStore.WriteFile(StoreFile, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("discord.json konnte nicht gespeichert werden: " + ex.Message); }
    }

    public void Dispose()
    {
        _focusTimer.Dispose();
        _life.Cancel();
        ClosePipe();
    }
}
