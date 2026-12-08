using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace XeneonDeck;

/// <summary>
/// Kalenderkonten fuer Widgets mit "host": "calendar". Konten (CalDAV mit Benutzer/Passwort oder ICS-Links)
/// liegen verschluesselt in calendar.json (DPAPI, ganze Datei). Passwoerter und ICS-Adressen verlassen den Host nie:
/// Widgets bekommen nur Termine, die Einstellungen nur Name, Rechner und Benutzer.
/// Abgeglichen wird, wenn ein Widget danach fragt (Deck.request calendarRefresh), hoechstens einmal pro Minute;
/// mit force (Knopf im Widget, Einstellungen) hoechstens alle 10 Sekunden.
/// Alle oeffentlichen Methoden laufen auf dem UI-Thread.
/// </summary>
internal sealed class CalendarService : IDisposable
{
    private static readonly string[] Palette = ["#7c9cff", "#ff7c9c", "#5fd3a0", "#ffb35c", "#b88cff", "#4fc3f7", "#f06292", "#aed581"];
    private static readonly TimeSpan MinInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MinForced = TimeSpan.FromSeconds(10);

    private readonly string _file;
    private readonly Func<HttpMessageHandler?> _handler;
    private readonly List<Account> _accounts = [];
    private readonly Dictionary<string, List<CalEvent>> _events = [];   // je Kalender-Id
    private JsonObject? _widgetState;
    private DateTime _lastSync = DateTime.MinValue;
    private Task? _sync;
    private readonly CancellationTokenSource _cts = new();

    public event Action? Changed;

    /// <param name="file">calendar.json (Standard im Konfigurationsordner; Tests geben einen eigenen Pfad).</param>
    /// <param name="handler">Nur fuer Tests: eigener HTTP-Handler.</param>
    public CalendarService(string? file = null, Func<HttpMessageHandler?>? handler = null)
    {
        _file = file ?? Path.Combine(AppPaths.ConfigDir, "calendar.json");
        _handler = handler ?? (() => null);
        Load();
    }

    internal sealed class Account
    {
        public string Id = "", Kind = "caldav", Name = "", Url = "", User = "", Password = "";
        public List<CalInfo> Calendars = [];
        public string? Error;
        public DateTime? Synced;

        /// <summary>Stabile, kurze Id eines Kalenders (fuer die Auswahl je Widget).</summary>
        public string CalId(CalInfo c) => Id + "-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c.Url)))[..8].ToLowerInvariant();
    }

    internal IReadOnlyList<Account> Accounts => _accounts;

    // ------------------------------------------------------------------ Speichern

    private void Load()
    {
        try
        {
            if (SecureStore.ReadFile(_file) is not { } text || JsonNode.Parse(text) is not JsonObject root) return;
            foreach (var n in root["accounts"]?.AsArray() ?? [])
            {
                if (n is not JsonObject a) continue;
                var acc = new Account
                {
                    Id = Str(a["id"]), Kind = Str(a["kind"]), Name = Str(a["name"]), Url = Str(a["url"]),
                    User = Str(a["user"]), Password = Str(a["password"]),
                };
                foreach (var c in a["calendars"]?.AsArray() ?? [])
                    if (c is JsonObject co) acc.Calendars.Add(new CalInfo(Str(co["url"]), Str(co["name"]), co["color"]?.ToString()));
                if (acc.Id.Length > 0 && acc.Url.Length > 0) _accounts.Add(acc);
            }
        }
        catch (Exception ex) { Log.Write("Kalender: calendar.json nicht lesbar: " + ex.Message); }
    }

    private void Save()
    {
        var arr = new JsonArray();
        foreach (var a in _accounts)
            arr.Add(new JsonObject
            {
                ["id"] = a.Id, ["kind"] = a.Kind, ["name"] = a.Name, ["url"] = a.Url, ["user"] = a.User, ["password"] = a.Password,
                ["calendars"] = new JsonArray(a.Calendars.Select(c => (JsonNode)new JsonObject { ["url"] = c.Url, ["name"] = c.Name, ["color"] = c.Color }).ToArray()),
            });
        try { SecureStore.WriteFile(_file, new JsonObject { ["accounts"] = arr }.ToJsonString()); }
        catch (Exception ex) { Log.Write("Kalender: Speichern fehlgeschlagen: " + ex.Message); }
    }

    private static string Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    // ------------------------------------------------------------------ Konten

    /// <summary>Konto pruefen (Verbindung, Kalender finden) und bei Erfolg speichern. Fehler als CalendarException.</summary>
    public async Task<Account> AddAsync(string kind, string name, string url, string user, string password)
    {
        if (kind is not ("caldav" or "ics")) throw new CalendarException("Unbekannte Kontoart.");
        var uri = CalDavClient.NormalizeUrl(url);
        if (kind == "caldav" && (user.Length == 0 || password.Length == 0)) throw new CalendarException("Benutzername und Passwort eintragen.");
        var acc = new Account
        {
            Id = Convert.ToHexString(RandomNumberGenerator.GetBytes(4)).ToLowerInvariant(),
            Kind = kind, Url = uri.AbsoluteUri, User = user.Trim(), Password = password,
        };
        var (cals, events) = await Task.Run(() => FetchAccount(acc, _cts.Token));
        if (cals.Count == 0) throw new CalendarException("Im Konto wurden keine Kalender gefunden.");
        acc.Calendars = cals;
        acc.Name = name.Trim().Length > 0 ? name.Trim() : kind == "ics" ? cals[0].Name : uri.Host;
        acc.Synced = DateTime.Now;
        _accounts.Add(acc);
        Save();
        foreach (var (id, list) in events) _events[id] = list;
        Log.Write($"Kalender: Konto {acc.Kind} {uri.Host} hinzugefuegt, {cals.Count} Kalender");
        Publish();
        return acc;
    }

    public void Remove(string id)
    {
        var acc = _accounts.FirstOrDefault(a => a.Id == id);
        if (acc == null) return;
        _accounts.Remove(acc);
        foreach (var k in _events.Keys.Where(k => k.StartsWith(acc.Id + "-", StringComparison.Ordinal)).ToList()) _events.Remove(k);
        Save();
        Publish();
    }

    // ------------------------------------------------------------------ Abgleich

    /// <summary>Alle Konten neu laden, wenn der letzte Abgleich mindestens eine Minute her ist (force: zehn Sekunden).</summary>
    public void Refresh(bool force = false)
    {
        if (_sync != null || _accounts.Count == 0) return;
        if (DateTime.Now - _lastSync < (force ? MinForced : MinInterval)) return;
        _lastSync = DateTime.Now;
        _sync = SyncAsync();
    }

    /// <summary>Laufender Abgleich (fuer Tests).</summary>
    internal Task Pending => _sync ?? Task.CompletedTask;

    private async Task SyncAsync()
    {
        try
        {
            Publish();   // "syncing" anzeigen
            foreach (var acc in _accounts.ToList())
            {
                try
                {
                    var (cals, events) = await Task.Run(() => FetchAccount(acc, _cts.Token));
                    if (!_accounts.Contains(acc)) continue;   // waehrenddessen entfernt
                    acc.Calendars = cals;
                    foreach (var k in _events.Keys.Where(k => k.StartsWith(acc.Id + "-", StringComparison.Ordinal)).ToList()) _events.Remove(k);
                    foreach (var (id, list) in events) _events[id] = list;
                    acc.Error = null;
                    acc.Synced = DateTime.Now;
                }
                catch (OperationCanceledException) { return; }
                catch (Exception ex)
                {
                    // Alte Termine bleiben stehen, das Widget zeigt den Fehler klein an
                    acc.Error = ex is CalendarException ? ex.Message : "Abgleich fehlgeschlagen: " + ex.Message;
                    Log.Write($"Kalender {acc.Kind} {SafeHost(acc.Url)}: {ex.Message}");
                }
            }
            Save();
        }
        finally
        {
            _sync = null;
            Publish();
        }
    }

    /// <summary>Zeitraum der Termine: ab Wochenbeginn vor dem Monatsersten (Monatsansicht) bis gut drei Monate voraus.</summary>
    internal static (DateTime From, DateTime To) Window(DateTime now)
    {
        var first = new DateTime(now.Year, now.Month, 1);
        return (first.AddDays(-7), first.AddMonths(4));
    }

    /// <summary>Auf einem Hintergrund-Thread: Kalenderliste und Termine eines Kontos.</summary>
    private (List<CalInfo> Calendars, Dictionary<string, List<CalEvent>> Events) FetchAccount(Account acc, CancellationToken ct)
    {
        var (from, to) = Window(DateTime.Now);
        var uri = new Uri(acc.Url);
        using var client = new CalDavClient(uri, acc.User, acc.Password, _handler());
        var events = new Dictionary<string, List<CalEvent>>();
        if (acc.Kind == "ics")
        {
            var ics = client.GetAsync(uri, ct).GetAwaiter().GetResult();
            var cal = new CalInfo(acc.Url, ICalendar.CalendarName(ics) ?? (acc.Name.Length > 0 ? acc.Name : "Kalender"), null);
            events[acc.CalId(cal)] = ICalendar.Events(ics, from, to);
            return ([cal], events);
        }
        var cals = client.DiscoverAsync(uri, ct).GetAwaiter().GetResult();
        var fromUtc = from.ToUniversalTime().AddDays(-1);
        var toUtc = to.ToUniversalTime().AddDays(1);
        foreach (var c in cals)
        {
            var list = new List<CalEvent>();
            foreach (var ics in client.EventsAsync(new Uri(c.Url), fromUtc, toUtc, ct).GetAwaiter().GetResult())
                list.AddRange(ICalendar.Events(ics, from, to));
            list.Sort((a, b) => a.Start.CompareTo(b.Start));
            events[acc.CalId(c)] = list;
        }
        return (cals, events);
    }

    private static string SafeHost(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "?";

    // ------------------------------------------------------------------ Zustand

    private void Publish()
    {
        _widgetState = null;
        Changed?.Invoke();
    }

    /// <summary>Fuer Widgets: Kalender und Termine, nie Zugangsdaten oder Adressen.</summary>
    public JsonObject WidgetState()
    {
        if (_widgetState == null)
        {
            var cals = new JsonArray();
            var events = new JsonArray();
            var i = 0;
            foreach (var acc in _accounts)
                foreach (var c in acc.Calendars)
                {
                    var id = acc.CalId(c);
                    cals.Add(new JsonObject { ["id"] = id, ["name"] = c.Name, ["account"] = acc.Name, ["color"] = c.Color ?? Palette[i++ % Palette.Length] });
                    if (!_events.TryGetValue(id, out var list)) continue;
                    foreach (var e in list)
                    {
                        var ev = new JsonObject
                        {
                            ["cal"] = id, ["title"] = e.Title.Length > 0 ? e.Title : "(ohne Titel)",
                            ["start"] = Iso(e.Start, e.AllDay), ["end"] = Iso(e.End, e.AllDay),
                        };
                        if (e.AllDay) ev["allDay"] = true;
                        if (e.Location != null) ev["location"] = Cut(e.Location, 200);
                        if (e.Description != null) ev["description"] = Cut(e.Description, 600);
                        events.Add(ev);
                    }
                }
            var errors = new JsonArray(_accounts.Where(a => a.Error != null).Select(a => (JsonNode)(a.Name + ": " + a.Error)).ToArray());
            _widgetState = new JsonObject
            {
                ["accounts"] = _accounts.Count, ["calendars"] = cals, ["events"] = events, ["errors"] = errors,
                ["syncing"] = _sync != null,
                ["updated"] = _accounts.Where(a => a.Synced != null).Select(a => a.Synced!.Value).DefaultIfEmpty().Max() is var t && t != default ? Iso(t, false) : null,
            };
        }
        return (JsonObject)_widgetState.DeepClone();
    }

    /// <summary>Fuer die Einstellungen: Konten ohne Passwort und ohne ICS-Adresse (die ist selbst ein Geheimnis).</summary>
    public JsonObject SettingsState() => new()
    {
        ["syncing"] = _sync != null,
        ["accounts"] = new JsonArray(_accounts.Select(a => (JsonNode)new JsonObject
        {
            ["id"] = a.Id, ["kind"] = a.Kind, ["name"] = a.Name, ["host"] = SafeHost(a.Url), ["user"] = a.User, ["error"] = a.Error,
            ["synced"] = a.Synced is { } s ? Iso(s, false) : null,
            ["calendars"] = new JsonArray(a.Calendars.Select(c => (JsonNode)new JsonObject { ["id"] = a.CalId(c), ["name"] = c.Name, ["color"] = c.Color }).ToArray()),
        }).ToArray()),
    };

    private static string Iso(DateTime t, bool dateOnly) =>
        t.ToString(dateOnly ? "yyyy-MM-dd" : "yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max] + "…";

    public void Dispose()
    {
        _cts.Cancel();
        _cts.Dispose();
    }
}
