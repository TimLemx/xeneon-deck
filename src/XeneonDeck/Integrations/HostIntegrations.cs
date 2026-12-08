using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations;

/// <summary>Liste aller Host-Integrationen. Eine neue Integration hier eintragen.</summary>
internal static class HostIntegrations
{
    public static List<IHostIntegration> Create(IHostContext ctx, WindowDock windows) =>
    [
        new TwitchIntegration(ctx),
        new DiscordIntegration(ctx),
        new SpotifyIntegration(ctx),
        new WindowIntegration(ctx, windows),
        new SysmonIntegration(ctx),
        new CalendarIntegration(ctx),
    ];

    internal static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

/// <summary>Twitch-Konto (Device Code Flow). Widgets mit "auth": "twitch" bekommen den Token.</summary>
internal sealed class TwitchIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly TwitchService _twitch;

    public TwitchIntegration(IHostContext ctx)
    {
        _ctx = ctx;
        _twitch = new TwitchService(ctx.Ui);
        _twitch.Changed += () => { Changed?.Invoke(); _ctx.PushStateToSettings(); };
        _twitch.Progress += p => { p["type"] = "twitchProgress"; _ctx.PostToSettings(p); };
    }

    public string Name => "twitch";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings) => _twitch.State(includeToken: !forSettings);

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "twitchRefresh") return false;
        _ = _twitch.RefreshAsync();
        return true;
    }

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "twitchConnect": _ = Connect(HostIntegrations.Text(message["clientId"]) ?? ""); return true;
            case "twitchWebLogin":
                _ctx.OpenWebLogin("https://www.twitch.tv/login", "Bei Twitch anmelden", "https://www.twitch.tv", "auth-token");
                return true;
            case "twitchCancel": _twitch.CancelConnect(); return true;
            case "twitchDisconnect": _twitch.Disconnect(); return true;
            default: return false;
        }
    }

    private async Task Connect(string clientId)
    {
        var result = new JsonObject { ["type"] = "twitchResult" };
        try
        {
            await _twitch.ConnectAsync(clientId);
            result["ok"] = true;
        }
        catch (OperationCanceledException)
        {
            result["ok"] = false;
            result["error"] = "Abgebrochen.";
        }
        catch (Exception ex)
        {
            result["ok"] = false;
            result["error"] = ex.Message;
            Log.Write("Twitch-Anmeldung: " + ex.Message);
        }
        _ctx.PostToSettings(result);
        if (result["ok"]?.GetValue<bool>() == true) _ctx.ActivateSettings();
    }

    public void Dispose() => _twitch.Dispose();
}

/// <summary>Discord-Client ueber lokales RPC. Widgets mit "auth": "discord".</summary>
internal sealed class DiscordIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly DiscordService _discord;

    public DiscordIntegration(IHostContext ctx)
    {
        _ctx = ctx;
        _discord = new DiscordService(ctx.Ui);
        _discord.Changed += () => Changed?.Invoke();
    }

    public string Name => "discord";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings) => _discord.State();

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "discord") return false;
        _ = _discord.Command(request);
        return true;
    }

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "discordConnect":
                _ = Connect(HostIntegrations.Text(message["clientId"]) ?? "", HostIntegrations.Text(message["clientSecret"]) ?? "");
                return true;
            case "discordDisconnect": _discord.Disconnect(); return true;
            default: return false;
        }
    }

    private async Task Connect(string clientId, string clientSecret)
    {
        var result = new JsonObject { ["type"] = "discordResult" };
        try
        {
            await _discord.ConnectAsync(clientId, clientSecret);
            result["ok"] = true;
        }
        catch (Exception ex)
        {
            result["ok"] = false;
            result["error"] = ex is TimeoutException ? "Discord läuft nicht oder hat nicht geantwortet." : ex.Message;
            Log.Write("Discord-Anmeldung: " + ex.Message);
        }
        _ctx.PostToSettings(result);
        Changed?.Invoke();
    }

    public void Dispose() => _discord.Dispose();
}

/// <summary>
/// Spotify-Anmeldung (Authorization Code Flow). Liefert nur den Verbindungscode an die Einstellungen;
/// der landet in den Widget-Einstellungen (Eigenschaft vom Typ "spotify"), das Widget spricht selbst mit Spotify.
/// </summary>
internal sealed class SpotifyIntegration(IHostContext ctx) : IHostIntegration
{
    private CancellationTokenSource? _cts;

    public string? Name => null;
    public event Action? Changed { add { } remove { } }

    public JsonNode? StateFor(string widgetId, bool forSettings) => null;

    /// <summary>Deck.request({ type: 'spotifyOpen', kind: 'artist', id }) – Seite in der Spotify-App oeffnen.</summary>
    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "spotifyOpen") return false;
        if (OpenUri(HostIntegrations.Text(request["kind"]), HostIntegrations.Text(request["id"])) is not { } uri)
        {
            Log.Write($"Widget {widgetId}: ungueltige Spotify-Seite");
            return true;
        }
        try
        {
            // Die Bitte kommt direkt nach dem Antippen: Spotify darf nach vorn kommen.
            AllowSetForegroundWindow(-1);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // Keine Spotify-App installiert: Webplayer im Standardbrowser
            Log.Write("Spotify-App nicht geoeffnet, nehme den Browser: " + ex.Message);
            WebHost.OpenExternal($"https://open.spotify.com/{uri.Split(':')[1]}/{uri.Split(':')[2]}");
        }
        return true;
    }

    /// <summary>spotify:-Link nur fuer bekannte Arten und echte Spotify-IDs (22 Zeichen Base62), sonst null.</summary>
    internal static string? OpenUri(string? kind, string? id) =>
        kind is "artist" or "show" && id is { Length: 22 } && id.All(char.IsAsciiLetterOrDigit) ? $"spotify:{kind}:{id}" : null;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "spotifyConnect": _ = Connect(message); return true;
            case "spotifyCancel": _cts?.Cancel(); return true;
            default: return false;
        }
    }

    public void SettingsClosed() => _cts?.Cancel();

    private async Task Connect(JsonObject msg)
    {
        var widgetId = HostIntegrations.Text(msg["widgetId"]) ?? "";
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var result = new JsonObject { ["type"] = "spotifyResult", ["widgetId"] = widgetId };
        try
        {
            var code = await SpotifyConnect.ConnectAsync(
                HostIntegrations.Text(msg["clientId"]) ?? "", HostIntegrations.Text(msg["clientSecret"]) ?? "", _cts.Token);
            result["ok"] = true;
            result["code"] = code;
        }
        catch (OperationCanceledException)
        {
            result["ok"] = false;
            result["error"] = "Abgebrochen.";
        }
        catch (Exception ex)
        {
            result["ok"] = false;
            result["error"] = ex.Message;
            Log.Write("Spotify-Anmeldung: " + ex.Message);
        }
        ctx.PostToSettings(result);
        if (result["ok"]?.GetValue<bool>() == true) ctx.ActivateSettings();
    }

    public void Dispose() => _cts?.Cancel();
}

/// <summary>
/// Fenster andocken (Widgets mit "native": "window"): Fensterliste, Andocken, Loesen.
/// Die Platzierung selbst (Kacheln, Seiten) macht TrayApp ueber WindowDock.SetTargets.
/// </summary>
internal sealed class WindowIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly WindowDock _windows;
    private readonly Dictionary<string, JsonArray> _lists = new();

    public WindowIntegration(IHostContext ctx, WindowDock windows)
    {
        _ctx = ctx;
        _windows = windows;
        _windows.Changed += () => Changed?.Invoke();
    }

    public string Name => "window";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings)
    {
        var st = _windows.State(widgetId);
        if (_lists.TryGetValue(widgetId, out var list)) st["list"] = list.DeepClone();
        return st;
    }

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        switch (type)
        {
            case "windowList":
                _lists[widgetId] = _windows.ListWindows(request["browsersOnly"]?.GetValue<bool>() != false);
                Changed?.Invoke();
                return true;
            case "dockWindow" when long.TryParse(HostIntegrations.Text(request["hwnd"]), out var hwnd):
                _lists.Remove(widgetId);
                _ctx.UpdateDocks();
                _windows.Dock(widgetId, new IntPtr(hwnd));
                Changed?.Invoke();
                return true;
            case "undockWindow":
                _windows.Undock(widgetId);
                Changed?.Invoke();
                return true;
            default:
                return false;
        }
    }

    /// <summary>WindowDock gehoert TrayApp (Platzierung) und wird dort freigegeben.</summary>
    public void Dispose() { }
}

/// <summary>
/// System-Monitor (Widgets mit "host": "sysmon"): CPU, GPU, Arbeitsspeicher, Netzwerk, Laufwerke.
/// Misst nur, solange ein solches Widget im Layout ist (siehe <see cref="SystemMonitor"/>).
/// </summary>
internal sealed class SysmonIntegration : IHostIntegration
{
    private readonly SystemMonitor _monitor;

    public SysmonIntegration(IHostContext ctx)
    {
        _monitor = new SystemMonitor(ctx.Ui);
        _monitor.Changed += () => Changed?.Invoke();
    }

    public string Name => "sysmon";
    public event Action? Changed;

    /// <summary>Die Einstellungen brauchen die Messwerte nicht (sonst baut sich der Inspektor jede Sekunde neu auf).</summary>
    public JsonNode? StateFor(string widgetId, bool forSettings) => forSettings ? null : _monitor.State();

    public void Dispose() => _monitor.Dispose();
}

/// <summary>
/// Kalender (Widgets mit "host": "calendar"): Konten verwalten die Einstellungen (Eigenschaft vom Typ "calendar"),
/// Widgets bekommen nur Termine. Details: <see cref="CalendarService"/>.
/// </summary>
internal sealed class CalendarIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly CalendarService _service;

    public CalendarIntegration(IHostContext ctx, CalendarService? service = null)
    {
        _ctx = ctx;
        _service = service ?? new CalendarService();
        _service.Changed += () => Changed?.Invoke();
    }

    public string Name => "calendar";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings) => forSettings ? _service.SettingsState() : _service.WidgetState();

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "calendarRefresh") return false;
        _service.Refresh(force: request["force"] is JsonValue f && f.TryGetValue<bool>(out var b) && b);
        return true;
    }

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "calendarAdd": _ = Add(message); return true;
            case "calendarRemove": _service.Remove(HostIntegrations.Text(message["account"]) ?? ""); return true;
            case "calendarRefresh": _service.Refresh(force: true); return true;
            default: return false;
        }
    }

    private async Task Add(JsonObject msg)
    {
        var result = new JsonObject { ["type"] = "calendarResult" };
        try
        {
            var acc = await _service.AddAsync(HostIntegrations.Text(msg["kind"]) ?? "", HostIntegrations.Text(msg["name"]) ?? "",
                HostIntegrations.Text(msg["url"]) ?? "", HostIntegrations.Text(msg["user"]) ?? "", HostIntegrations.Text(msg["password"]) ?? "");
            result["ok"] = true;
            result["text"] = $"„{acc.Name}“ verbunden, {acc.Calendars.Count} Kalender.";
        }
        catch (Exception ex)
        {
            result["ok"] = false;
            result["error"] = ex is CalendarException ? ex.Message : "Verbindung fehlgeschlagen: " + ex.Message;
            if (ex is not CalendarException) Log.Write("Kalender hinzufuegen: " + ex);
        }
        _ctx.PostToSettings(result);
    }

    public void Dispose() => _service.Dispose();
}
