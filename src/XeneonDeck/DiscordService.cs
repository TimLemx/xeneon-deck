using System.IO.Pipes;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace XeneonDeck;

/// <summary>
/// Verbindung zum laufenden Discord-Client ueber dessen lokale RPC-Schnittstelle (Named Pipe
/// "discord-ipc-N"). Liefert den aktuellen Sprachkanal mit Teilnehmern, wer spricht, und schaltet
/// Mikrofon/Kopfhoerer, Auflegen und Lautstaerke pro Person.
/// Benoetigt eine eigene Discord-App (Client ID + Secret); RPC ist fuer den App-Besitzer freigegeben.
/// </summary>
internal sealed class DiscordService : IDisposable
{
    private const string Scopes = "[\"rpc\",\"rpc.voice.read\",\"rpc.voice.write\",\"identify\"]";
    // Fuer den Text-Chat des Sprachkanals zusaetzlich (nur lesen; Schreiben kann die RPC-Schnittstelle nicht)
    private const string ChatScopes = "[\"rpc\",\"rpc.voice.read\",\"rpc.voice.write\",\"identify\",\"messages.read\"]";
    private static readonly string[] MessageEvents = ["MESSAGE_CREATE", "MESSAGE_UPDATE", "MESSAGE_DELETE"];
    private const int MaxMessages = 60;
    private const string RedirectUri = "http://localhost";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static string StoreFile => Path.Combine(AppPaths.ConfigDir, "discord.json");

    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _life = new();
    private NamedPipeClientStream? _pipe;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Dictionary<string, TaskCompletionSource<JsonObject>> _pending = new();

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
    private readonly object _gate = new();   // Zustand wird vom Lese-Thread und der Oberflaeche benutzt

    public event Action? Changed;

    public DiscordService(SynchronizationContext ui)
    {
        _ui = ui;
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

    private bool ChatAllowed => _scope?.Split(' ').Contains("messages.read") == true;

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
        await OpenPipe(_life.Token);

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
                    var res = await Send("SELECT_VOICE_CHANNEL", $"{{\"channel_id\":\"{jc}\",\"force\":true,\"timeout\":10}}", TimeSpan.FromSeconds(15));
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
                case "userVolume" when req["userId"]?.GetValue<string>() is { } uid:
                    var vol = Math.Clamp(req["volume"]?.GetValue<double>() ?? 100, 0, 200);
                    await Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{uid}\",\"volume\":{(int)vol}}}");
                    lock (_gate) if (_members.TryGetValue(uid, out var m)) m["volume"] = (int)vol;
                    break;
                case "userMute" when req["userId"]?.GetValue<string>() is { } uid2:
                    JsonObject? m2;
                    bool muted;
                    lock (_gate) muted = !(_members.TryGetValue(uid2, out m2) && m2["localMute"]?.GetValue<bool>() == true);
                    await Send("SET_USER_VOICE_SETTINGS", $"{{\"user_id\":\"{uid2}\",\"mute\":{muted.ToString().ToLowerInvariant()}}}");
                    lock (_gate) if (m2 != null) m2["localMute"] = muted;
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

    // ------------------------------------------------------------------ Kanalwahl

    private async Task LoadGuilds(string? prefer)
    {
        var res = await Send("GET_GUILDS", "{}");
        if (res["data"]?["guilds"] is not JsonArray list) { Log.Write("Discord: Serverliste – " + ErrorText(res)); return; }
        var guilds = new JsonArray(list.OfType<JsonObject>().Select(g => (JsonNode)new JsonObject
        {
            ["id"] = g["id"]?.GetValue<string>(),
            ["name"] = g["name"]?.GetValue<string>(),
            ["icon"] = g["icon_url"]?.GetValue<string>(),
        }).ToArray());
        string? first;
        lock (_gate)
        {
            _guilds = guilds;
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
            var voice = (res["data"]?["channels"] as JsonArray ?? [])
                .OfType<JsonObject>()
                .Where(c => c["type"] is JsonValue t && t.TryGetValue<int>(out var ty) && ty is 2 or 13)   // Sprach- und Stage-Kanaele
                .Select(c => c["id"]?.GetValue<string>())
                .OfType<string>()
                .ToList();

            // Details (Position, Leute im Kanal) parallel holen
            var details = await Task.WhenAll(voice.Select(async id =>
            {
                try { return (await Send("GET_CHANNEL", $"{{\"channel_id\":\"{id}\"}}"))["data"] as JsonObject; }
                catch { return null; }
            }));
            string? me, myChannel;
            lock (_gate) { me = _user?["id"]?.GetValue<string>(); myChannel = _channelId; }
            var channels = new JsonArray(details.OfType<JsonObject>()
                .Where(c => c["id"] != null)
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
            bool current;
            lock (_gate)
            {
                current = _browseGuildId == guildId;
                if (current) { _browseChannels = channels; _browseVoiceIds = voice; }
            }
            if (current) await SyncPresence();
        }
        finally
        {
            lock (_gate) if (_browseGuildId == guildId) _browseLoading = false;
            RaiseChanged();
        }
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
        _reauth = true;
        try
        {
            // AUTHORIZE geht nur auf einer frischen, noch nicht angemeldeten Verbindung
            _authenticated = false;
            ClosePipe();
            await OpenPipe(_life.Token);
            await AuthorizeOnPipe(ChatScopes);
            if (!ChatAllowed) throw new InvalidOperationException("Discord hat das Lesen von Nachrichten nicht freigegeben.");
            await Authenticate();
        }
        catch (Exception ex)
        {
            lock (_gate) _chatError = ex.Message;
            Log.Write("Discord: Chat-Freigabe – " + ex.Message);
            // Die Verbindungsschleife meldet sich mit dem bisherigen Token wieder an
            _authenticated = false;
            ClosePipe();
        }
        finally
        {
            _reauth = false;
            lock (_gate) _chatAuthorizing = false;
            RaiseChanged();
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
                    if (_pipe is not { IsConnected: true }) await OpenPipe(_life.Token);
                    if (DateTime.UtcNow > _expiresAt - TimeSpan.FromMinutes(5)) await RefreshToken();
                    await Authenticate();
                }
                await Task.Delay(5000, _life.Token);
                if (!_reauth && _pipe is not { IsConnected: true }) throw new IOException("Discord getrennt");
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
            case "MESSAGE_CREATE":
            case "MESSAGE_UPDATE":
                if (data?["channel_id"]?.GetValue<string>() is { } mc && mc == _chatChannel && data["message"] is JsonObject msg)
                {
                    var added = UpsertMessage(msg);
                    // Ungelesen zaehlen, solange der Chat zu ist (eigene Nachrichten nicht)
                    if (added && evt == "MESSAGE_CREATE" && !_chatOpen && msg["author"]?["id"]?.GetValue<string>() != _user?["id"]?.GetValue<string>())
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

    private async Task OpenPipe(CancellationToken ct)
    {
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
        _ = Task.Run(() => ReadLoop(_pipe));
        await WriteFrame(0, $"{{\"v\":1,\"client_id\":\"{_clientId}\"}}");
        var res = await ready.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
        if (res["evt"]?.GetValue<string>() != "READY") throw new InvalidOperationException(ErrorText(res) ?? "Discord lehnt die Verbindung ab (Client ID pruefen).");
    }

    private void ClosePipe()
    {
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
        _presenceSubs.Clear();   // Abos gelten nur fuer die jeweilige Verbindung
        lock (_gate) _chatChannel = null;
        lock (_pending)
        {
            foreach (var p in _pending.Values) p.TrySetException(new IOException("Discord getrennt"));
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
                if (op == 3) { await WriteFrame(4, Encoding.UTF8.GetString(body)); continue; }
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
                else if (cmd == "DISPATCH" && evt != null) OnEvent(evt, msg["data"] as JsonObject);
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(pipe, _pipe))
            {
                _authenticated = false;
                lock (_pending)
                {
                    foreach (var p in _pending.Values) p.TrySetException(ex);
                    _pending.Clear();
                }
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

    private async Task<JsonObject> Send(string cmd, string args, TimeSpan? timeout = null, string? evt = null)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_pending) _pending[nonce] = tcs;
        var payload = $"{{\"cmd\":\"{cmd}\",\"args\":{args},\"nonce\":\"{nonce}\"" + (evt != null ? $",\"evt\":\"{evt}\"" : "") + "}";
        await WriteFrame(1, payload);
        try
        {
            return await tcs.Task.WaitAsync(timeout ?? TimeSpan.FromSeconds(10));
        }
        finally
        {
            lock (_pending) _pending.Remove(nonce);
        }
    }

    private static string? ErrorText(JsonObject? res) =>
        res?["data"]?["message"]?.GetValue<string>() is { } m ? "Discord: " + m : null;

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
            SecureStore.WriteFile(StoreFile, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("discord.json konnte nicht gespeichert werden: " + ex.Message); }
    }

    public void Dispose()
    {
        _life.Cancel();
        ClosePipe();
    }
}
