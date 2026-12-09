using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using XeneonDeck.Integrations.Calendar;

namespace XeneonDeck.Tests;

public class ICalendarTests
{
    private static string Cal(params string[] events) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nX-WR-CALNAME:Privat\r\n" + string.Join("", events) + "END:VCALENDAR\r\n";

    private static string Ev(string body) => "BEGIN:VEVENT\r\n" + body.Replace("\n", "\r\n").TrimEnd() + "\r\nEND:VEVENT\r\n";

    private static readonly DateTime From = new(2026, 12, 1), To = new(2027, 1, 1);

    [Fact]
    public void Einfach_Ganztaegig_UndText()
    {
        var ics = Cal(
            Ev("UID:a\nDTSTART:20261207T150000\nDTEND:20261207T163000\nSUMMARY:Zahnarzt\\, Kontrolle\nLOCATION:Praxis\n Müller"),
            Ev("UID:b\nDTSTART;VALUE=DATE:20261224\nDTEND;VALUE=DATE:20261227\nSUMMARY:Weihnachten\nBEGIN:VALARM\nSUMMARY:Erinnerung\nEND:VALARM"));
        var list = ICalendar.Events(ics, From, To);
        Assert.Equal("Privat", ICalendar.CalendarName(ics));
        Assert.Equal(2, list.Count);
        Assert.Equal("Zahnarzt, Kontrolle", list[0].Title);
        Assert.Equal("PraxisMüller", list[0].Location);   // gefaltete Zeile
        Assert.Equal(new DateTime(2026, 12, 7, 16, 30, 0), list[0].End);
        Assert.True(list[1].AllDay);
        Assert.Equal("Weihnachten", list[1].Title);       // SUMMARY im VALARM ueberschreibt nicht
        Assert.Equal(new DateTime(2026, 12, 27), list[1].End);
    }

    [Fact]
    public void Zeitzone_Utc_UndTzid_WerdenInOrtszeitUmgerechnet()
    {
        var ics = Cal(
            Ev("UID:u\nDTSTART:20261207T120000Z\nDURATION:PT1H\nSUMMARY:UTC"),
            Ev("UID:t\nDTSTART;TZID=America/New_York:20261207T090000\nDTEND;TZID=America/New_York:20261207T100000\nSUMMARY:NY"),
            Ev("UID:w\nDTSTART;TZID=\"W. Europe Standard Time\":20261207T090000\nDURATION:PT30M\nSUMMARY:Outlook"));
        var list = ICalendar.Events(ics, From, To).ToDictionary(e => e.Title);
        DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(utc, TimeZoneInfo.Local);
        Assert.Equal(Local(new DateTime(2026, 12, 7, 12, 0, 0)), list["UTC"].Start);
        Assert.Equal(Local(new DateTime(2026, 12, 7, 14, 0, 0)), list["NY"].Start);        // New York im Winter UTC-5
        Assert.Equal(Local(new DateTime(2026, 12, 7, 8, 0, 0)), list["Outlook"].Start);    // Berlin im Winter UTC+1
        Assert.Equal(TimeSpan.FromMinutes(30), list["Outlook"].End - list["Outlook"].Start);
    }

    [Fact]
    public void Woechentlich_MitAusnahmenUndGeaendertemTermin()
    {
        var ics = Cal(
            Ev("UID:s\nDTSTART:20261102T180000\nDTEND:20261102T190000\nRRULE:FREQ=WEEKLY;BYDAY=MO,WE\nEXDATE:20261209T180000\nSUMMARY:Sport"),
            Ev("UID:s\nRECURRENCE-ID:20261214T180000\nDTSTART:20261214T200000\nDTEND:20261214T210000\nSUMMARY:Sport spät"));
        var days = ICalendar.Events(ics, From, To).Select(e => e.Start.ToString("dd HH")).ToList();
        Assert.Equal(["02 18", "07 18", "14 20", "16 18", "21 18", "23 18", "28 18", "30 18"], days);
    }

    [Fact]
    public void Monatlich_LetzterWerktag_UndCount()
    {
        // Outlook: letzter Werktag im Monat
        var ics = Cal(Ev("UID:m\nDTSTART:20260130T090000\nRRULE:FREQ=MONTHLY;BYDAY=MO,TU,WE,TH,FR;BYSETPOS=-1\nSUMMARY:Abrechnung"),
                      Ev("UID:c\nDTSTART:20261201T080000\nRRULE:FREQ=DAILY;INTERVAL=2;COUNT=3\nSUMMARY:Tablette"));
        var list = ICalendar.Events(ics, new DateTime(2026, 11, 1), new DateTime(2027, 2, 1));
        Assert.Equal(["2026-11-30", "2026-12-31", "2027-01-29"], list.Where(e => e.Title == "Abrechnung").Select(e => e.Start.ToString("yyyy-MM-dd")));
        Assert.Equal(["01", "03", "05"], list.Where(e => e.Title == "Tablette").Select(e => e.Start.ToString("dd")));
    }

    [Fact]
    public void Jaehrlich_Geburtstag_UndUntil_UndAbgesagt()
    {
        var ics = Cal(Ev("UID:g\nDTSTART;VALUE=DATE:19900312\nRRULE:FREQ=YEARLY\nSUMMARY:Geburtstag"),
                      Ev("UID:u\nDTSTART:20261201T100000\nRRULE:FREQ=WEEKLY;UNTIL=20261215T100000\nSUMMARY:Kurs"),
                      Ev("UID:x\nDTSTART:20261210T100000\nSTATUS:CANCELLED\nSUMMARY:Fällt aus"),
                      Ev("UID:z\nDTSTART:20261211T100000\nRRULE:FREQ=MONTHLY;BYDAY=2FR\nSUMMARY:Stammtisch"));
        var list = ICalendar.Events(ics, new DateTime(2026, 12, 1), new DateTime(2027, 4, 1));
        Assert.Equal(new DateTime(2027, 3, 12), Assert.Single(list, e => e.Title == "Geburtstag").Start);
        Assert.Equal(3, list.Count(e => e.Title == "Kurs"));
        Assert.DoesNotContain(list, e => e.Title == "Fällt aus");
        Assert.Equal(["2026-12-11", "2027-01-08", "2027-02-12", "2027-03-12"], list.Where(e => e.Title == "Stammtisch").Select(e => e.Start.ToString("yyyy-MM-dd")));
    }

    [Fact]
    public void AlteTaeglicheSerie_LiefertTermineImZeitraum()
    {
        var ics = Cal(Ev("UID:d\nDTSTART:19950101T070000\nRRULE:FREQ=DAILY\nSUMMARY:Aufstehen"));
        Assert.Equal(31, ICalendar.Events(ics, From, To).Count);
    }
}

public class CalDavTests
{
    [Theory]
    [InlineData("caldav.icloud.com", "icloud.com")]
    [InlineData("p42-caldav.icloud.com", "icloud.com")]
    [InlineData("dav.example.co.uk", "example.co.uk")]
    [InlineData("localhost", "localhost")]
    public void Site(string host, string site) => Assert.Equal(site, CalDavClient.Site(host));

    [Fact]
    public void NurHttps_WebcalWirdHttps()
    {
        Assert.Equal("https://example.org/cal.ics", CalDavClient.NormalizeUrl("webcal://example.org/cal.ics").AbsoluteUri);
        Assert.Throws<CalendarException>(() => CalDavClient.NormalizeUrl("http://example.org/cal.ics"));
        Assert.Throws<CalendarException>(() => CalDavClient.NormalizeUrl("ftp://example.org/cal.ics"));
        Assert.Equal("http://localhost:8080/dav", CalDavClient.NormalizeUrl("http://localhost:8080/dav").AbsoluteUri);
    }

    [Fact]
    public async Task ICloud_KalenderFinden_ZugangsdatenNurAnIcloud()
    {
        var fake = new FakeICloud();
        using var client = new CalDavClient(new Uri("https://caldav.icloud.com/"), "ich@example.com", "abcd-efgh", fake);
        var cals = await client.DiscoverAsync(new Uri("https://caldav.icloud.com/"), default);
        var cal = Assert.Single(cals);   // Erinnerungen (nur VTODO) fallen weg
        Assert.Equal("Privat", cal.Name);
        Assert.Equal("#ff2968", cal.Color);
        Assert.Equal("https://p42-caldav.icloud.com/123/calendars/privat/", cal.Url);
        var data = await client.EventsAsync(new Uri(cal.Url), DateTime.UtcNow, DateTime.UtcNow.AddDays(30), default);
        Assert.Contains("SUMMARY:Termin", Assert.Single(data));
        Assert.All(fake.Requests, r => Assert.True(r.Auth, r.Url));   // alle Anfragen an Apples Kalender-Server mit Anmeldung
        Assert.All(fake.Requests, r => Assert.Contains(r.Method, new[] { "GET", "PROPFIND", "REPORT" }));   // nur lesen
    }

    [Theory]
    [InlineData("https://caldav.icloud.com/", true)]
    [InlineData("https://p42-caldav.icloud.com:443/123/", true)]
    [InlineData("https://www.icloud.com/", false)]          // andere iCloud-Dienste bekommen das Passwort nicht
    [InlineData("https://p42-contacts.icloud.com/", false)]
    [InlineData("https://caldav.icloud.com.evil.example/", false)]
    [InlineData("http://caldav.icloud.com/", false)]
    public void ICloudPasswort_NurAnKalenderServer(string url, bool allowed)
    {
        using var client = new CalDavClient(new Uri("https://caldav.icloud.com/"), "u", "p", new FakeHandler(_ => new HttpResponseMessage()));
        Assert.Equal(allowed, client.MaySendCredentials(new Uri(url)));
    }

    [Fact]
    public async Task Weiterleitung_ZuFremderDomain_BekommtKeinPasswort()
    {
        var fake = new FakeHandler(req => req.RequestUri!.Host == "cal.example.org"
            ? Redirect("https://evil.example.net/x.ics")
            : Ok("BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n"));
        using var client = new CalDavClient(new Uri("https://cal.example.org/a.ics"), "u", "geheim", fake);
        await client.GetAsync(new Uri("https://cal.example.org/a.ics"), default);
        Assert.True(fake.Requests[0].Auth);
        Assert.Equal("evil.example.net", new Uri(fake.Requests[1].Url).Host);
        Assert.False(fake.Requests[1].Auth);
    }

    [Fact]
    public async Task Weiterleitung_AufHttp_WirdAbgelehnt()
    {
        var fake = new FakeHandler(_ => Redirect("http://cal.example.org/a.ics"));
        using var client = new CalDavClient(new Uri("https://cal.example.org/a.ics"), null, null, fake);
        await Assert.ThrowsAsync<CalendarException>(() => client.GetAsync(new Uri("https://cal.example.org/a.ics"), default));
        Assert.Single(fake.Requests);
    }

    [Fact]
    public async Task FalschesPasswort_VerstaendlicheMeldung()
    {
        var fake = new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var client = new CalDavClient(new Uri("https://caldav.icloud.com/"), "u", "falsch", fake);
        var ex = await Assert.ThrowsAnyAsync<CalendarException>(() => client.DiscoverAsync(new Uri("https://caldav.icloud.com/"), default));
        Assert.Contains("app-spezifisches Passwort", ex.Message);
    }

    internal static HttpResponseMessage Ok(string body, int code = 200) =>
        new((HttpStatusCode)code) { Content = new StringContent(body, Encoding.UTF8, code == 207 ? "application/xml" : "text/calendar") };

    internal static HttpResponseMessage Redirect(string to) =>
        new(HttpStatusCode.Redirect) { Headers = { Location = new Uri(to) } };
}

/// <summary>Spielt einen Server nach und merkt sich jede Anfrage (mit oder ohne Anmeldung).</summary>
internal class FakeHandler(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
{
    public List<(string Method, string Url, bool Auth)> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Requests.Add((request.Method.Method, request.RequestUri!.AbsoluteUri, request.Headers.Authorization != null));
        var res = answer(request);
        res.RequestMessage = request;
        return Task.FromResult(res);
    }
}

/// <summary>iCloud-Ablauf: .well-known → Principal → calendar-home-set auf anderem Rechner → Kalender → Termine.</summary>
internal sealed class FakeICloud() : FakeHandler(Answer)
{
    // Heute, damit der Termin immer im abgefragten Zeitraum liegt
    private static string Ics => "BEGIN:VCALENDAR\r\nBEGIN:VEVENT\r\nUID:1\r\nDTSTART:" + DateTime.UtcNow.ToString("yyyyMMdd") + "T100000Z\r\nSUMMARY:Termin\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n";

    private static HttpResponseMessage Answer(HttpRequestMessage req)
    {
        var u = req.RequestUri!;
        string Ms(string inner) => "<?xml version=\"1.0\"?><d:multistatus xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\" xmlns:a=\"http://apple.com/ns/ical/\">" + inner + "</d:multistatus>";
        return (u.Host, u.AbsolutePath, req.Method.Method) switch
        {
            ("caldav.icloud.com", "/.well-known/caldav", _) => CalDavTests.Redirect("https://caldav.icloud.com/"),
            ("caldav.icloud.com", "/", "PROPFIND") => CalDavTests.Ok(Ms("<d:response><d:href>/</d:href><d:propstat><d:prop><d:current-user-principal><d:href>/123/principal/</d:href></d:current-user-principal></d:prop></d:propstat></d:response>"), 207),
            ("caldav.icloud.com", "/123/principal/", "PROPFIND") => CalDavTests.Ok(Ms("<d:response><d:href>/123/principal/</d:href><d:propstat><d:prop><c:calendar-home-set><d:href>https://p42-caldav.icloud.com:443/123/calendars/</d:href></c:calendar-home-set></d:prop></d:propstat></d:response>"), 207),
            ("p42-caldav.icloud.com", "/123/calendars/", "PROPFIND") => CalDavTests.Ok(Ms(
                "<d:response><d:href>/123/calendars/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/></d:resourcetype></d:prop></d:propstat></d:response>" +
                "<d:response><d:href>/123/calendars/privat/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/><c:calendar/></d:resourcetype><d:displayname>Privat</d:displayname><a:calendar-color>#FF2968FF</a:calendar-color><c:supported-calendar-component-set><c:comp name=\"VEVENT\"/></c:supported-calendar-component-set></d:prop></d:propstat></d:response>" +
                "<d:response><d:href>/123/calendars/tasks/</d:href><d:propstat><d:prop><d:resourcetype><d:collection/><c:calendar/></d:resourcetype><d:displayname>Erinnerungen</d:displayname><c:supported-calendar-component-set><c:comp name=\"VTODO\"/></c:supported-calendar-component-set></d:prop></d:propstat></d:response>"), 207),
            ("p42-caldav.icloud.com", "/123/calendars/privat/", "REPORT") => CalDavTests.Ok(Ms(
                "<d:response><d:href>/123/calendars/privat/1.ics</d:href><d:propstat><d:prop><c:calendar-data>" + Ics + "</c:calendar-data></d:prop></d:propstat></d:response>"), 207),
            _ => new HttpResponseMessage(HttpStatusCode.NotFound),
        };
    }
}

public class CalendarServiceTests
{
    [Fact]
    public async Task Konto_VerschluesseltGespeichert_KeineGeheimnisseInZustaenden()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "calendar.json");
        var svc = new CalendarService(file, () => new FakeICloud());
        var acc = await svc.AddAsync("caldav", "", "https://caldav.icloud.com", "ich@example.com", "abcd-efgh-ijkl");
        Assert.Equal("caldav.icloud.com", acc.Name);
        Assert.DoesNotContain("abcd-efgh-ijkl", File.ReadAllText(file));
        Assert.DoesNotContain("ich@example.com", File.ReadAllText(file));

        var widget = svc.WidgetState().ToJsonString();
        var settings = svc.SettingsState().ToJsonString();
        foreach (var s in new[] { widget, settings })
        {
            Assert.DoesNotContain("abcd-efgh-ijkl", s);
            Assert.DoesNotContain("p42-caldav", s);   // Adressen bleiben im Host
        }
        Assert.Contains("ich@example.com", settings);
        Assert.DoesNotContain("ich@example.com", widget);
        Assert.Single(svc.WidgetState()["events"]!.AsArray(), e => e!["title"]!.ToString() == "Termin");
        Assert.Equal("#ff2968", svc.WidgetState()["calendars"]![0]!["color"]!.ToString());

        // Neu laden aus der Datei
        var again = new CalendarService(file);
        Assert.Equal("abcd-efgh-ijkl", Assert.Single(again.Accounts).Password);
        again.Remove(acc.Id);
        Assert.Empty(new CalendarService(file).Accounts);
    }

    [Fact]
    public async Task IcsLink_ErscheintNichtInDenEinstellungen()
    {
        using var dir = new TempDir();
        var url = "https://calendar.google.com/calendar/ical/abc/private-GEHEIM123/basic.ics";
        var svc = new CalendarService(Path.Combine(dir.Path, "calendar.json"),
            () => new FakeHandler(_ => CalDavTests.Ok("BEGIN:VCALENDAR\r\nX-WR-CALNAME:Google privat\r\nEND:VCALENDAR\r\n")));
        var acc = await svc.AddAsync("ics", "", url, "", "");
        Assert.Equal("Google privat", acc.Name);
        Assert.DoesNotContain("GEHEIM123", svc.SettingsState().ToJsonString());
        Assert.DoesNotContain("GEHEIM123", svc.WidgetState().ToJsonString());
        Assert.Contains("calendar.google.com", svc.SettingsState().ToJsonString());
    }

    [Fact]
    public async Task Fehler_BeimHinzufuegen_SpeichertNichts()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "calendar.json");
        var svc = new CalendarService(file, () => new FakeHandler(_ => new HttpResponseMessage(HttpStatusCode.Unauthorized)));
        await Assert.ThrowsAnyAsync<CalendarException>(() => svc.AddAsync("caldav", "", "https://caldav.icloud.com", "u", "p"));
        await Assert.ThrowsAnyAsync<CalendarException>(() => svc.AddAsync("ics", "", "http://example.org/a.ics", "", ""));
        Assert.Empty(svc.Accounts);
        Assert.False(File.Exists(file));
    }
}
