using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Verbindung zum laufenden Discord-Client ueber dessen lokale RPC-Schnittstelle (Named Pipe "discord-ipc-N").
/// Bedienung: README.md, Abschnitt "Discord". Benoetigt eine eigene Discord-App (Client ID + Secret).
/// Diese Klasse verbindet und meldet an, verteilt Befehle und Ereignisse an die Bereiche und setzt deren Zustand
/// zusammen: <see cref="VoiceChannel"/>, <see cref="ChannelBrowser"/>, <see cref="TextChannels"/>,
/// <see cref="Notifications"/> und <see cref="VoiceChat"/>.
/// </summary>
internal sealed class DiscordService : IDisposable
{
    private static readonly string[] BaseScopes = ["rpc", "rpc.voice.read", "rpc.voice.write", DiscordSession.NotesScope, "identify"];

    private readonly DiscordSession _s;
    private readonly VoiceChannel _voice;
    private readonly TextChannels _text;
    private readonly ChannelBrowser _browser;
    private readonly Notifications _notes;
    private readonly VoiceChat _chat;
    private readonly SemaphoreSlim _ownLock = new(1, 1);   // ein Abgleich des eigenen Kanals zur Zeit
    private bool _running;
    private volatile bool _reauth;   // Freigabe wird gerade neu eingeholt -> Verbindungsschleife haelt still
    private string _status = "Nicht verbunden";

    public DiscordService(SynchronizationContext ui)
    {
        _s = new DiscordSession(ui);
        _voice = new VoiceChannel(_s);
        _text = new TextChannels(_s);
        _browser = new ChannelBrowser(_s, _voice, _text, SyncOwnChannel);
        _notes = new Notifications(_s, _text, _browser);
        _chat = new VoiceChat(_s, _voice, AuthorizeExtra);
        _s.Ipc.Event += OnEvent;
        _s.Ipc.Lost += () => _s.Authenticated = false;
        _s.Account.Load();
        if (_s.Account.RefreshToken != null) Start();
    }

    public event Action? Changed
    {
        add => _s.Changed += value;
        remove => _s.Changed -= value;
    }

    public bool Configured => _s.Account.Configured;

    /// <summary>Zustand fuer Widget und Einstellungen (ohne Tokens).</summary>
    public JsonObject State()
    {
        lock (_s.Gate)
        {
            var state = new JsonObject
            {
                ["configured"] = Configured,
                ["connected"] = _s.Authenticated,
                ["status"] = _status,
                ["clientId"] = _s.Account.ClientId,
                ["user"] = _s.User?.DeepClone(),
            };
            _voice.WriteState(state);
            _browser.WriteState(state);
            _notes.WriteState(state);
            _chat.WriteState(state);
            return state;
        }
    }

    // ------------------------------------------------------------------ Einrichten

    /// <summary>Erstverbindung: Discord fragt im Client nach Erlaubnis, danach bleibt die Verbindung bestehen.</summary>
    public async Task ConnectAsync(string clientId, string clientSecret)
    {
        _s.Account.SetClient(clientId, clientSecret);
        ClosePipe();
        await _s.Ipc.ConnectAsync(_s.Account.ClientId, _s.Life);
        await AuthorizeOnPipe(Scopes());
        await Authenticate();
        Start();
    }

    public void Disconnect()
    {
        _s.Account.SignOut();
        _s.Authenticated = false;
        ClosePipe();
        Reset(signedOut: true);
        SetStatus("Nicht verbunden");
    }

    /// <summary>Grundrechte, alle schon erteilten Zusatzrechte und extra (sonst ginge beim Nachfragen eine Freigabe verloren).</summary>
    private string Scopes(string? extra = null)
    {
        var list = new List<string>(BaseScopes);
        foreach (var s in new[] { DiscordSession.ChatScope, extra })
            if (s != null && (s == extra || _s.HasScope(s)) && !list.Contains(s)) list.Add(s);
        return "[" + string.Join(",", list.Select(s => "\"" + s + "\"")) + "]";
    }

    /// <summary>AUTHORIZE auf der (frischen, noch nicht angemeldeten) Verbindung, dann Code gegen Tokens tauschen.</summary>
    private async Task AuthorizeOnPipe(string scopes)
    {
        var auth = await _s.Send("AUTHORIZE", $"{{\"client_id\":\"{_s.Account.ClientId}\",\"scopes\":{scopes}}}", TimeSpan.FromMinutes(3));
        // Bei Ablehnung steht in data.code eine Fehlernummer (Zahl), kein Code-String
        if (auth["evt"].Str() == "ERROR" || auth["data"]?["code"].Str() is not { } code)
            throw new InvalidOperationException(DiscordIpc.ErrorText(auth) ?? "Discord hat keine Freigabe erteilt.");
        await _s.Account.ExchangeCode(code);
    }

    /// <summary>Recht scope zusaetzlich einholen (Dialog im Discord-Client). Fehlertext oder null.</summary>
    private async Task<string?> AuthorizeExtra(string scope, string denied)
    {
        _reauth = true;
        try
        {
            // AUTHORIZE geht nur auf einer frischen, noch nicht angemeldeten Verbindung
            _s.Authenticated = false;
            ClosePipe();
            await _s.Ipc.ConnectAsync(_s.Account.ClientId, _s.Life);
            await AuthorizeOnPipe(Scopes(scope));
            if (!_s.HasScope(scope)) throw new InvalidOperationException(denied);
            await Authenticate();
            return null;
        }
        catch (Exception ex)
        {
            Log.Write($"Discord: Freigabe {scope} – " + ex.Message);
            // Gleich mit dem bisherigen Token wieder anmelden (noch unter _reauth). Sonst haelt die
            // Verbindungsschleife die geschlossene Leitung fuer "Discord laeuft nicht" und wartet 10 s.
            _s.Authenticated = false;
            ClosePipe();
            try
            {
                await _s.Ipc.ConnectAsync(_s.Account.ClientId, _s.Life);
                await Authenticate();
            }
            catch (Exception rex)
            {
                Log.Write("Discord: Wiederanmelden nach Freigabe – " + rex.Message);
                _s.Authenticated = false;
                ClosePipe();
            }
            return ex.Message;
        }
        finally
        {
            _reauth = false;
        }
    }

    // ------------------------------------------------------------------ Befehle aus dem Widget

    public async Task Command(JsonObject req)
    {
        if (!_s.Authenticated) return;
        static string? Id(JsonNode? n) => n.Str() is { } s && DiscordFormat.IsId(s) ? s : null;
        try
        {
            switch (req["cmd"].Str())
            {
                case "toggleMute": await _voice.ToggleMute(); break;
                case "toggleDeaf": await _voice.ToggleDeaf(); break;
                case "leave": await _voice.Leave(); break;
                case "join" when Id(req["channelId"]) is { } channel: await _voice.Join(channel); break;
                case "userVolume" when Id(req["userId"]) is { } user: await _voice.SetUserVolume(user, (int)Math.Clamp(req["volume"].Num(100), 0, 200)); break;
                case "userMute" when Id(req["userId"]) is { } user: await _voice.ToggleUserMute(user); break;
                case "guilds": await _browser.LoadGuilds(Id(req["prefer"])); break;
                case "browse" when req["guildId"].Str() is { } guild: await _browser.Browse(guild); break;
                case "home": await _browser.LoadHome(req["force"].Bool()); break;
                case "chatOpen": await _chat.Open(); break;
                case "chatClose": _chat.Close(); break;
                case "chatAuthorize": await _chat.Authorize(); break;
                case "openText" when Id(req["channelId"]) is { } text:
                    _notes.DismissChannel(text);
                    await OpenInDiscord(text, Id(req["guildId"]));
                    break;
                case "noteDismiss" when req["id"].Str() is { } note: _notes.Dismiss(note); break;
                case "notesClear": _notes.Clear(); break;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Discord-Befehl: " + ex.Message);
        }
    }

    /// <summary>
    /// Discord am PC nach vorn holen und dort den Kanal oeffnen. Die Anfrage kommt direkt nach dem Antippen,
    /// darum darf diese App den Vordergrund vergeben (sie hat die letzte Eingabe bekommen).
    /// </summary>
    private async Task OpenInDiscord(string channelId, string? guildId)
    {
        var shown = new TaskCompletionSource<bool>();
        _s.Post(() => shown.TrySetResult(DiscordWindow.Show()));
        var res = await _s.Send("SELECT_TEXT_CHANNEL", $"{{\"channel_id\":\"{channelId}\",\"timeout\":5}}", TimeSpan.FromSeconds(8));
        var ok = res["evt"].Str() != "ERROR";
        if (!ok) Log.Write("Discord: Kanal oeffnen – " + DiscordIpc.ErrorText(res));
        // Fenster nur im Tray oder Kanal nicht gewechselt: ueber den Discord-Link oeffnen
        if (!ok || !await shown.Task) _s.Post(() => DiscordWindow.OpenLink(channelId, guildId));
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
        while (!_s.Life.IsCancellationRequested && _s.Account.RefreshToken != null)
        {
            try
            {
                if (_reauth) { await Task.Delay(1000, _s.Life); continue; }   // Freigabe-Dialog laeuft
                if (!_s.Authenticated)
                {
                    if (!_s.Ipc.IsConnected) await _s.Ipc.ConnectAsync(_s.Account.ClientId, _s.Life);
                    if (_s.Account.NeedsRefresh) await _s.Account.Refresh();
                    await Authenticate();
                }
                await Task.Delay(5000, _s.Life);
                if (!_reauth && !_s.Ipc.IsConnected) throw new IOException("Discord getrennt");
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                _s.Authenticated = false;
                ClosePipe();
                Reset(signedOut: false);
                SetStatus(ex is FileNotFoundException or TimeoutException or IOException ? "Discord läuft nicht" : "Fehler: " + ex.Message);
                try { await Task.Delay(10_000, _s.Life); } catch { break; }
            }
        }
        _running = false;
    }

    private async Task Authenticate()
    {
        var res = await _s.Send("AUTHENTICATE", $"{{\"access_token\":\"{_s.Account.AccessToken}\"}}");
        if (res["evt"].Str() == "ERROR")
        {
            // Token abgelaufen -> einmal erneuern und nochmal
            await _s.Account.Refresh();
            res = await _s.Send("AUTHENTICATE", $"{{\"access_token\":\"{_s.Account.AccessToken}\"}}");
            if (res["evt"].Str() == "ERROR") throw new InvalidOperationException(DiscordIpc.ErrorText(res) ?? "Anmeldung abgelehnt");
        }
        var u = res["data"]?["user"] as JsonObject;
        _s.User = u == null ? null : new JsonObject
        {
            ["id"] = u["id"].Str(),
            ["name"] = DiscordFormat.Name(u),
            ["avatar"] = DiscordFormat.Avatar(u),
        };
        _s.Authenticated = true;
        SetStatus("Verbunden");

        await _s.Send("SUBSCRIBE", "{}", evt: "VOICE_CHANNEL_SELECT");
        await _s.Send("SUBSCRIBE", "{}", evt: "VOICE_SETTINGS_UPDATE");
        // Ping/Zustand der Sprachverbindung, neue Server und Kanaele (ohne Argumente, nur Meldung)
        foreach (var evt in new[] { "VOICE_CONNECTION_STATUS", "GUILD_CREATE", "CHANNEL_CREATE" })
        {
            var r = await _s.Send("SUBSCRIBE", "{}", evt: evt);
            if (r["evt"].Str() == "ERROR") Log.Write($"Discord: Abo {evt} – " + DiscordIpc.ErrorText(r));
        }
        if (_s.HasScope(DiscordSession.NotesScope))
        {
            var nr = await _s.Send("SUBSCRIBE", "{}", evt: "NOTIFICATION_CREATE");
            if (nr["evt"].Str() == "ERROR") Log.Write("Discord: Benachrichtigungen – " + DiscordIpc.ErrorText(nr));
        }
        _voice.ApplySettings((await _s.Send("GET_VOICE_SETTINGS", "{}"))["data"] as JsonObject);
        await SwitchChannel(await _voice.FetchSelected());
    }

    /// <summary>Eigener Sprachkanal gewechselt: Kanal, Live-Belegung und Text-Chat folgen.</summary>
    private async Task SwitchChannel(JsonObject? channel)
    {
        await _voice.Switch(channel);
        await _browser.SyncPresence();   // Beitreten/Verlassen im eigenen Kanal
        _s.RaiseChanged();
        await _chat.Sync();
    }

    /// <summary>
    /// Eigenen Kanal mit Discord abgleichen: gleich geblieben -> Teilnehmer neu; gewechselt (selbst oder von
    /// jemand anderem verschoben) -> umstellen. Verschieben meldet Discord nicht immer per VOICE_CHANNEL_SELECT,
    /// darum kommt das auch nach Beitreten/Verlassen (ChannelBrowser).
    /// </summary>
    private async Task SyncOwnChannel()
    {
        bool switched;
        await _ownLock.WaitAsync(_s.Life);
        try
        {
            var channel = await _voice.FetchSelected();
            switched = !_voice.Refresh(channel);
            if (switched) await SwitchChannel(channel);
        }
        finally { _ownLock.Release(); }
        if (!switched) return;
        var follow = _browser.FollowChannelSwitch();
        // Direkt nach dem Wechsel fehlen in Discords Antwort oft noch Teilnehmer -> kurz danach nochmal
        await Task.Delay(1500, _s.Life);
        if (_s.Authenticated) await SyncOwnChannel();
        await follow;
    }

    // ------------------------------------------------------------------ Ereignisse

    private void OnEvent(string evt, JsonObject? data)
    {
        if (evt == "VOICE_CHANNEL_SELECT")
        {
            _ = Task.Run(async () =>
            {
                try { await SyncOwnChannel(); }
                catch (OperationCanceledException) { }
                catch (Exception ex) { Log.Write("Discord: Kanalwechsel – " + ex.Message); }
            });
            return;
        }
        lock (_s.Gate)
        {
            // Neue Nachricht in einem Textkanal des angezeigten Servers gehoert nur dorthin
            if (_text.OnEvent(evt, data)) return;
            _voice.OnEvent(evt, data);
            _browser.OnEvent(evt, data);
            _notes.OnEvent(evt, data);
            _chat.OnEvent(evt, data);
        }
    }

    private void SetStatus(string s)
    {
        _status = s;
        _s.RaiseChanged();
    }

    /// <summary>Leitung schliessen. Abos gelten nur fuer die jeweilige Verbindung.</summary>
    private void ClosePipe()
    {
        _s.Ipc.Close();
        _browser.ConnectionClosed();
        _text.ConnectionClosed();
        lock (_s.Gate)
        {
            _voice.ConnectionClosed();
            _chat.ConnectionClosed();
        }
    }

    /// <summary>Getrennt (signedOut: auch abgemeldet): Zustand der Bereiche leeren.</summary>
    private void Reset(bool signedOut)
    {
        lock (_s.Gate)
        {
            _voice.Reset();
            _browser.Reset(signedOut);
            _text.Reset(signedOut);
            _notes.Reset(signedOut);
            _chat.Reset();
        }
        _s.RaiseChanged();
    }

    public void Dispose()
    {
        _notes.Dispose();
        _s.Cancel();
        ClosePipe();
    }
}
