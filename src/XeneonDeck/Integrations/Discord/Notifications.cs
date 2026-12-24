using System.Text;
using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Hinweise "an dich": NOTIFICATION_CREATE kommt, wenn Discord benachrichtigen wuerde (Direktnachricht,
/// Erwaehnung). Steht Discord mit einem Chat im Vordergrund, gilt dieser als gelesen (siehe CheckFocus).
/// </summary>
internal sealed class Notifications : IDisposable
{
    private const int MaxNotes = 20;

    private readonly DiscordSession _s;
    private readonly TextChannels _text;
    private readonly ChannelBrowser _browser;
    private readonly List<JsonObject> _notes = new();   // neueste zuerst
    // Kanal, den Discord gerade im Vordergrund zeigt (aus dem Fenstertitel; gilt als gelesen)
    private readonly System.Threading.Timer _focusTimer;
    private string? _focusChannel;
    private uint _fgPid;
    private bool _fgIsDiscord;

    public Notifications(DiscordSession session, TextChannels text, ChannelBrowser browser)
    {
        _s = session;
        _text = text;
        _browser = browser;
        _focusTimer = new System.Threading.Timer(_ => CheckFocus(), null, 1000, 1000);
    }

    /// <summary>Anteil am Widget-Zustand. Aufruf unter Gate.</summary>
    public void WriteState(JsonObject state)
    {
        state["notes"] = new JsonObject
        {
            ["allowed"] = _s.HasScope(DiscordSession.NotesScope),
            ["list"] = new JsonArray(_notes.Select(n => (JsonNode)n.DeepClone()).ToArray()),
        };
        state["focus"] = _focusChannel;
    }

    /// <summary>Aufruf unter Gate.</summary>
    public void OnEvent(string evt, JsonObject? data)
    {
        if (evt == "NOTIFICATION_CREATE") Add(data);
    }

    public void Dismiss(string id) => Remove(n => n["id"].Str() == id);
    public void DismissChannel(string channelId) => Remove(n => n["channelId"].Str() == channelId);
    public void Clear() => Remove(_ => true);

    private void Remove(Predicate<JsonObject> match)
    {
        lock (_s.Gate) _notes.RemoveAll(match);
        _s.RaiseChanged();
    }

    /// <summary>Abgemeldet: alles vergessen. Aufruf unter Gate.</summary>
    public void Reset(bool signedOut)
    {
        if (signedOut) _notes.Clear();
    }

    public void Dispose() => _focusTimer.Dispose();

    /// <summary>Benachrichtigung fuers Widget: Kanal, Titel, Text, Bild. Null, wenn unbrauchbar.</summary>
    internal static JsonObject? MapNote(JsonObject? d)
    {
        var channel = d?["channel_id"].Str();
        if (d == null || channel == null || !DiscordFormat.IsId(channel)) return null;
        var m = d["message"] as JsonObject;
        var guild = m?["guild_id"].Str();
        var body = d["body"].Str() ?? m?["content"].Str() ?? "";
        return new JsonObject
        {
            ["id"] = m?["id"].Str() ?? Guid.NewGuid().ToString("N"),
            ["channelId"] = channel,
            ["guildId"] = guild != null && DiscordFormat.IsId(guild) ? guild : null,
            ["dm"] = guild == null,
            ["authorId"] = m?["author"]?["id"].Str(),
            ["title"] = d["title"].Str() ?? "Discord",
            ["body"] = body.Length > 160 ? body[..160] + " …" : body,
            ["icon"] = d["icon_url"].Str(),
            ["time"] = m?["timestamp"].Str() ?? DateTime.UtcNow.ToString("o"),
        };
    }

    /// <summary>Benachrichtigung vorn einreihen (ohne eigene und doppelte). Aufruf unter Gate.</summary>
    private void Add(JsonObject? data)
    {
        if (MapNote(data) is not { } n) return;
        if (n["authorId"].Str() is { } a && a == _s.UserId) return;
        if (n["channelId"].Str() == _focusChannel) return;   // steht gerade offen in Discord
        var id = n["id"].Str()!;
        _notes.RemoveAll(x => x["id"].Str() == id);
        _notes.Insert(0, n);
        if (_notes.Count > MaxNotes) _notes.RemoveRange(MaxNotes, _notes.Count - MaxNotes);
        _s.RaiseChanged();
        _ = ResolveNames(n, n["channelId"].Str()!, n["guildId"].Str());
    }

    /// <summary>Kanal- bzw. Gruppenname und Servername nachladen (zum Erkennen im Discord-Fenstertitel).</summary>
    private async Task ResolveNames(JsonObject note, string channelId, string? guildId)
    {
        try
        {
            string? ch, guild;
            lock (_s.Gate)
            {
                ch = _text.All.FirstOrDefault(t => t.Id == channelId)?.Name;
                guild = guildId == null ? null : _browser.GuildName(guildId);
            }
            ch ??= (await _s.Send("GET_CHANNEL", $"{{\"channel_id\":\"{channelId}\"}}"))["data"]?["name"].Str();
            if (guildId != null) guild ??= (await _s.Send("GET_GUILD", $"{{\"guild_id\":\"{guildId}\",\"timeout\":5}}"))["data"]?["name"].Str();
            lock (_s.Gate) { note["channelName"] = ch; note["guildName"] = guild; }
        }
        catch (Exception ex) { Log.Write("Discord: Name zum Hinweis – " + ex.Message); }
    }

    // ------------------------------------------------------------------ Gelesen in Discord

    /// <summary>
    /// Jede Sekunde: Steht Discord mit einem Chat im Vordergrund, verschwinden die Hinweise dazu und der
    /// Textkanal verliert im Widget "neu" (das Widget vergleicht mit "focus").
    /// </summary>
    private void CheckFocus()
    {
        try
        {
            if (!_s.Authenticated) return;
            lock (_s.Gate) if (_notes.Count == 0 && _text.All.Count == 0 && _focusChannel == null) return;   // nichts zu pruefen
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
                // Minimiert bleibt Discord oft Vordergrundfenster (wenn kein anderes Fenster den Fokus nimmt),
                // der Chat ist dann aber nicht zu sehen und Hinweise dazu sollen ankommen.
                if (_fgIsDiscord && !Native.IsIconic(h) && Native.IsWindowVisible(h))
                {
                    var sb = new StringBuilder(512);
                    Native.GetWindowText(h, sb, sb.Capacity);
                    var (dm, group, ch, guild) = DiscordWindow.ParseTitle(sb.ToString());
                    lock (_s.Gate) channel = FindChannel(dm, group, ch, guild);
                }
            }
            bool changed;
            lock (_s.Gate)
            {
                changed = channel != _focusChannel;
                _focusChannel = channel;
                if (channel != null) changed |= _notes.RemoveAll(n => n["channelId"].Str() == channel) > 0;
            }
            if (changed) _s.RaiseChanged();
        }
        catch (Exception ex) { Log.Write("Discord: Vordergrund pruefen – " + ex.Message); }
    }

    /// <summary>Kanal-ID zum Fenstertitel: aus den Hinweisen und den geladenen Textkanaelen. Aufruf unter Gate.</summary>
    private string? FindChannel(string? dm, string? group, string? ch, string? guild)
    {
        if (dm != null)
            return _notes.FirstOrDefault(n => n["dm"].Bool() && Same(n["title"].Str(), dm))?["channelId"].Str();
        if (group != null) return _notes.FirstOrDefault(n => IsGroup(n, group))?["channelId"].Str();
        if (ch == null) return null;
        return _notes.FirstOrDefault(n => Same(n["channelName"].Str(), ch) && Same(n["guildName"].Str(), guild))?["channelId"].Str()
            ?? _text.All.FirstOrDefault(t => Same(t.Name, ch) && Same(_browser.GuildName(t.GuildId), guild))?.Id;
    }

    /// <summary>
    /// Gehoert der Hinweis zur Gruppe aus dem Fenstertitel? Discord betitelt ihn mit "Absender (Gruppe)";
    /// sonst zaehlt der nachgeladene Name.
    /// </summary>
    internal static bool IsGroup(JsonObject note, string group) => note["dm"].Bool()
        && (Same(note["channelName"].Str(), group)
            || note["title"].Str()?.Trim().EndsWith($" ({group})", StringComparison.CurrentCultureIgnoreCase) == true);

    private static bool Same(string? a, string? b) => a != null && b != null
        && string.Equals(a.Trim().TrimStart('#'), b.Trim().TrimStart('#'), StringComparison.CurrentCultureIgnoreCase);
}
