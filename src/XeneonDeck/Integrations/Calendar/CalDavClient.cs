using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Xml.Linq;

namespace XeneonDeck.Integrations.Calendar;

/// <summary>Ein Kalender eines CalDAV-Kontos oder ein ICS-Abo.</summary>
internal sealed record CalInfo(string Url, string Name, string? Color);

/// <summary>Verstaendliche Fehlermeldung fuer den Nutzer (deutsch), wird in den Einstellungen angezeigt.</summary>
internal class CalendarException(string message) : Exception(message);

/// <summary>
/// Liest Kalender ueber CalDAV (RFC 4791) oder als ICS-Datei. Nur lesend.
/// Sicherheit: nur https (http nur fuer localhost), Zertifikate werden normal geprueft, Weiterleitungen
/// folgen wir selbst und schicken die Zugangsdaten nur an Rechner derselben Domain (z. B. *.icloud.com).
/// Adressen von ICS-Abos sind selbst Geheimnisse und tauchen nie im Log auf.
/// </summary>
internal sealed class CalDavClient : IDisposable
{
    private static readonly XNamespace D = "DAV:";
    private static readonly XNamespace C = "urn:ietf:params:xml:ns:caldav";
    private static readonly XNamespace Apple = "http://apple.com/ns/ical/";
    private const int MaxBytes = 20 * 1024 * 1024;

    private readonly HttpClient _http;
    private readonly string? _user, _password;
    private readonly string _site;

    /// <param name="baseUrl">Adresse, die der Nutzer eingetragen hat; bestimmt, wohin Zugangsdaten duerfen.</param>
    public CalDavClient(Uri baseUrl, string? user, string? password, HttpMessageHandler? handler = null)
    {
        CheckScheme(baseUrl);
        _user = string.IsNullOrEmpty(user) ? null : user;
        _password = password;
        _site = Site(baseUrl.Host);
        _http = handler != null
            ? new HttpClient(handler, disposeHandler: false)
            : new HttpClient(new SocketsHttpHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All });
        _http.Timeout = TimeSpan.FromSeconds(30);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("XeneonDeck/1.0");
    }

    /// <summary>webcal:// wird zu https://, alles ausser https (und http auf localhost) ist verboten.</summary>
    public static Uri NormalizeUrl(string url)
    {
        url = url.Trim();
        if (url.StartsWith("webcal://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("webcals://", StringComparison.OrdinalIgnoreCase))
            url = "https://" + url[(url.IndexOf("://", StringComparison.Ordinal) + 3)..];
        if (!url.Contains("://", StringComparison.Ordinal)) url = "https://" + url;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u)) throw new CalendarException("Die Adresse ist ungültig.");
        CheckScheme(u);
        return u;
    }

    private static void CheckScheme(Uri u)
    {
        if (u.Scheme == Uri.UriSchemeHttps) return;
        if (u.Scheme == Uri.UriSchemeHttp && u.IsLoopback) return;
        throw new CalendarException("Nur verschlüsselte Adressen (https://) sind erlaubt.");
    }

    /// <summary>
    /// "Seite" eines Rechners fuer die Frage, ob Zugangsdaten mitdürfen: die letzten zwei Namensteile,
    /// bei Laendern mit zweiteiliger Endung (co.uk, com.au ...) drei. IP-Adressen nur genau gleich.
    /// </summary>
    internal static string Site(string host)
    {
        host = host.ToLowerInvariant().TrimEnd('.');
        if (IPAddress.TryParse(host, out _)) return host;
        var p = host.Split('.');
        if (p.Length <= 2) return host;
        var take = p[^1].Length == 2 && p[^2] is "co" or "com" or "org" or "net" or "gov" or "ac" or "edu" or "ne" or "or" ? 3 : 2;
        return string.Join('.', p[^Math.Min(take, p.Length)..]);
    }

    internal bool MaySendCredentials(Uri u)
    {
        if (u.Scheme != Uri.UriSchemeHttps && !u.IsLoopback || Site(u.Host) != _site) return false;
        // Ein app-spezifisches Apple-Passwort gilt auch fuer Mail und Kontakte: nur an die Kalender-Server von Apple
        return _site != "icloud.com" || ICloudCalDav.IsMatch(u.Host);
    }

    private static readonly System.Text.RegularExpressions.Regex ICloudCalDav =
        new(@"^(p\d+-)?caldav\.icloud\.com$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Nur lesende Anfragen; Schreiben (PUT, DELETE, MKCALENDAR ...) gibt es in diesem Client nicht.</summary>
    private static readonly HashSet<string> ReadOnly = ["GET", "PROPFIND", "REPORT"];

    // ------------------------------------------------------------------ ICS

    /// <summary>ICS-Datei laden (Abo-Link). Zugangsdaten nur, wenn eingetragen.</summary>
    public async Task<string> GetAsync(Uri url, CancellationToken ct)
    {
        using var res = await SendAsync(HttpMethod.Get, url, null, null, ct);
        var text = await ReadAsync(res, ct);
        if (!text.Contains("BEGIN:VCALENDAR", StringComparison.OrdinalIgnoreCase))
            throw new CalendarException("Unter der Adresse liegt kein Kalender (keine iCalendar-Datei).");
        return text;
    }

    // ------------------------------------------------------------------ CalDAV

    /// <summary>Kalender des Kontos finden: Principal → calendar-home-set → Kalender mit VEVENT.</summary>
    public async Task<List<CalInfo>> DiscoverAsync(Uri baseUrl, CancellationToken ct)
    {
        var candidates = new List<Uri>();
        if (baseUrl.AbsolutePath is "/" or "") candidates.Add(new Uri(baseUrl, "/.well-known/caldav"));
        candidates.Add(baseUrl);

        Uri? principal = null, start = null;
        foreach (var c in candidates)
        {
            try
            {
                var (doc, at) = await PropfindAsync(c, 0, "<d:current-user-principal/><c:calendar-home-set/><d:resourcetype/>", ct);
                start ??= at;
                var home = HrefOf(doc, C + "calendar-home-set", at);
                if (home != null) return await CalendarsAsync(home, ct);
                principal = HrefOf(doc, D + "current-user-principal", at);
                if (principal != null) break;
                // Eingetragen wurde direkt ein Kalender
                if (IsCalendar(doc.Descendants(D + "response").FirstOrDefault()))
                    return await CalendarsAsync(at, ct, depth: 0);
            }
            catch (CalendarException ex) when (ex is not AuthException && c != candidates[^1]) { }
        }
        if (principal != null)
        {
            var (doc, at) = await PropfindAsync(principal, 0, "<c:calendar-home-set/>", ct);
            var home = HrefOf(doc, C + "calendar-home-set", at);
            if (home != null) return await CalendarsAsync(home, ct);
        }
        // Manche Server nennen nichts: die Adresse selbst als Sammlung von Kalendern versuchen
        var list = await CalendarsAsync(start ?? baseUrl, ct);
        if (list.Count == 0) throw new CalendarException("Auf dem Server wurden keine Kalender gefunden. Stimmt die Adresse?");
        return list;
    }

    private async Task<List<CalInfo>> CalendarsAsync(Uri home, CancellationToken ct, int depth = 1)
    {
        var (doc, at) = await PropfindAsync(home, depth,
            "<d:resourcetype/><d:displayname/><a:calendar-color/><c:supported-calendar-component-set/>", ct);
        var list = new List<CalInfo>();
        foreach (var r in doc.Descendants(D + "response"))
        {
            if (!IsCalendar(r)) continue;
            var comps = r.Descendants(C + "comp").Select(x => (string?)x.Attribute("name")).ToList();
            if (comps.Count > 0 && !comps.Contains("VEVENT")) continue;   // reine Aufgabenlisten
            var href = (string?)r.Element(D + "href");
            if (href == null) continue;
            var name = r.Descendants(D + "displayname").FirstOrDefault()?.Value;
            var color = r.Descendants(Apple + "calendar-color").FirstOrDefault()?.Value;
            list.Add(new CalInfo(new Uri(at, href).AbsoluteUri, string.IsNullOrWhiteSpace(name) ? "Kalender" : name.Trim(), NormalizeColor(color)));
        }
        return list;
    }

    /// <summary>Termine eines Kalenders im Zeitraum (Serien kommen ganz, ausgerechnet wird in <see cref="ICalendar"/>).</summary>
    public async Task<List<string>> EventsAsync(Uri calendar, DateTime fromUtc, DateTime toUtc, CancellationToken ct)
    {
        var body = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <c:calendar-query xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav">
              <d:prop><c:calendar-data/></d:prop>
              <c:filter><c:comp-filter name="VCALENDAR"><c:comp-filter name="VEVENT">
                <c:time-range start="{Utc(fromUtc)}" end="{Utc(toUtc)}"/>
              </c:comp-filter></c:comp-filter></c:filter>
            </c:calendar-query>
            """;
        using var res = await SendAsync(new HttpMethod("REPORT"), calendar, body, "1", ct);
        var doc = ParseXml(await ReadAsync(res, ct));
        return doc.Descendants(C + "calendar-data").Select(x => x.Value).Where(v => v.Length > 0).ToList();
    }

    private static string Utc(DateTime t) => t.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private async Task<(XDocument Doc, Uri At)> PropfindAsync(Uri url, int depth, string props, CancellationToken ct)
    {
        var body = $"""
            <?xml version="1.0" encoding="utf-8"?>
            <d:propfind xmlns:d="DAV:" xmlns:c="urn:ietf:params:xml:ns:caldav" xmlns:a="http://apple.com/ns/ical/"><d:prop>{props}</d:prop></d:propfind>
            """;
        using var res = await SendAsync(new HttpMethod("PROPFIND"), url, body, depth.ToString(CultureInfo.InvariantCulture), ct);
        return (ParseXml(await ReadAsync(res, ct)), res.RequestMessage?.RequestUri ?? url);
    }

    private static bool IsCalendar(XElement? response) =>
        response?.Descendants(D + "resourcetype").Elements(C + "calendar").Any() == true;

    private static Uri? HrefOf(XDocument doc, XName prop, Uri at)
    {
        var href = doc.Descendants(prop).Elements(D + "href").FirstOrDefault()?.Value.Trim();
        return string.IsNullOrEmpty(href) ? null : new Uri(at, href);
    }

    internal static XDocument ParseXml(string xml)
    {
        try { return XDocument.Parse(xml); }
        catch (Exception) { throw new CalendarException("Der Server hat keine gültige CalDAV-Antwort geschickt. Stimmt die Adresse?"); }
    }

    /// <summary>"#FF2968FF" (mit Deckkraft, Apple) → "#ff2968".</summary>
    internal static string? NormalizeColor(string? c)
    {
        c = c?.Trim();
        if (string.IsNullOrEmpty(c) || c[0] != '#' || c.Length < 7) return null;
        var hex = c[1..7];
        return hex.All(Uri.IsHexDigit) ? "#" + hex.ToLowerInvariant() : null;
    }

    // ------------------------------------------------------------------ HTTP

    internal sealed class AuthException(string message) : CalendarException(message);

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, string? body, string? depth, CancellationToken ct)
    {
        if (!ReadOnly.Contains(method.Method)) throw new InvalidOperationException("Kalender werden nur gelesen: " + method.Method);
        for (var hop = 0; hop < 6; hop++)
        {
            CheckScheme(url);
            using var req = new HttpRequestMessage(method, url);
            if (body != null) req.Content = new StringContent(body, Encoding.UTF8, "application/xml");
            if (depth != null) req.Headers.Add("Depth", depth);
            if (_user != null && MaySendCredentials(url))
                req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
                    Convert.ToBase64String(Encoding.UTF8.GetBytes(_user + ":" + _password)));
            HttpResponseMessage res;
            try { res = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (HttpRequestException ex) { throw new CalendarException("Server nicht erreichbar (" + url.Host + "): " + ex.Message); }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new CalendarException("Der Server antwortet nicht (" + url.Host + ")."); }

            var code = (int)res.StatusCode;
            if (code is 301 or 302 or 303 or 307 or 308 && res.Headers.Location is { } loc)
            {
                res.Dispose();
                url = new Uri(url, loc);
                if (code == 303) { method = HttpMethod.Get; body = null; }
                continue;
            }
            if (res.IsSuccessStatusCode) return res;
            res.Dispose();
            throw code switch
            {
                401 => new AuthException(_user == null
                    ? "Der Kalender verlangt eine Anmeldung."
                    : "Benutzername oder Passwort falsch. Bei iCloud braucht es ein app-spezifisches Passwort."),
                403 => new AuthException("Zugriff verweigert."),
                404 => new CalendarException("Nicht gefunden (404). Stimmt die Adresse?"),
                _ => new CalendarException("Der Server meldet Fehler " + code + "."),
            };
        }
        throw new CalendarException("Zu viele Weiterleitungen.");
    }

    private static async Task<string> ReadAsync(HttpResponseMessage res, CancellationToken ct)
    {
        if (res.Content.Headers.ContentLength > MaxBytes) throw new CalendarException("Der Kalender ist zu groß.");
        await using var s = await res.Content.ReadAsStreamAsync(ct);
        using var ms = new MemoryStream();
        var buf = new byte[81920];
        int n;
        while ((n = await s.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n);
            if (ms.Length > MaxBytes) throw new CalendarException("Der Kalender ist zu groß.");
        }
        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    public void Dispose() => _http.Dispose();
}
