using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace XeneonDeck.WebTests;

/// <summary>
/// Bilder der Einstellungsseite fuer die Gestaltung, ohne die App und ohne echte Konfiguration:
///   dotnet run --project tests/XeneonDeck.WebTests -c Release -- --screenshots &lt;ordner&gt;
/// Spielt einen typischen Host-Zustand nach (zwei Seiten, Stapel, freier Bereich, eigenes und kaputtes Widget)
/// und speichert PNGs in mehreren Fenstergroessen und Auswahlzustaenden.
/// </summary>
internal static class Screenshots
{
    private const string Deck = "https://deck.xeneon.example";

    public static async Task RunAsync(Form form, WebView2 web, string temp, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(temp, "profile"));
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        var frames = new List<CoreWebView2Frame>();
        core.FrameCreated += (_, e) => frames.Add(e.Frame);
        core.SetVirtualHostNameToFolderMapping(WebHost.Host, WebHost.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.AddWebResourceRequestedFilter("https://*." + WidgetCatalog.Domain + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = WebHost.WidgetResponse(env, new Uri(e.Request.Uri));
        core.Settings.AreDefaultScriptDialogsEnabled = false;

        // Antwort auf "ready": Zustand fuer die Einstellungen bzw. Konfiguration fuer die Shell
        JsonObject reply = State();
        core.WebMessageReceived += (_, e) =>
        {
            if (JsonNode.Parse(e.WebMessageAsJson)?["type"]?.ToString() == "ready")
                core.PostWebMessageAsJson(reply.ToJsonString());
        };

        async Task Shot(string name, int w, int h, string? js = null, bool full = false)
        {
            form.ClientSize = new Size(w, h);
            await core.ExecuteScriptAsync("window.scrollTo(0,0)");
            if (js != null) await core.ExecuteScriptAsync(js);
            await Task.Delay(400);
            if (full)
            {
                var sh = int.Parse(Unwrap(await core.ExecuteScriptAsync("String(document.documentElement.scrollHeight)")));
                form.ClientSize = new Size(w, Math.Min(sh, 4000));
                await Task.Delay(400);
            }
            using var file = File.Create(Path.Combine(outDir, name + ".png"));
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            Console.WriteLine("Bild: " + file.Name);
        }

        await Navigate(core, Deck + "/settings/index.html");
        await Task.Delay(1500);
        // Element in der Liste waehlen (nicht in der Vorschau: die reagiert auf pointerdown, nicht auf click)
        const string clickItem = "document.querySelector('#items [data-id=\"{0}\"]')?.click()";
        const string view = "document.querySelector('#tabs [data-view=\"{0}\"]')?.click()";
        await Shot("1-start", 1500, 940);
        await Shot("2-uhr-voll", 1500, 940, string.Format(clickItem, "clock-1"), full: true);
        await Shot("3-spotify-voll", 1500, 940, string.Format(clickItem, "sp-1"), full: true);
        await Shot("3-twitch-im-stapel", 1500, 940, string.Format(clickItem, "tw-1"));
        await Shot("4-menue", 1500, 940, "document.getElementById('btnAdd').click()");
        await Shot("5-allgemein-voll", 1500, 940, "document.body.click();" + string.Format(view, "general"), full: true);
        await Shot("6-klein", 1000, 660, string.Format(view, "layout") + ";" + string.Format(clickItem, "clock-1"));
        await Shot("6-klein-voll", 1000, 660, full: true);
        await Shot("7-allgemein-klein-voll", 1000, 660, string.Format(view, "general"), full: true);
        await Shot("7-kalender-voll", 1500, 940, string.Format(view, "layout") + ";document.querySelector('#pages [data-page=\"1\"]')?.click();" + string.Format(clickItem, "cal-1"), full: true);
        await Shot("7-kalender-hinzufuegen", 1500, 940, "document.getElementById('calAdd')?.click()", full: true);

        // System-Monitor in mehreren Kachelgroessen, mit echten Messwerten dieses Rechners
        reply = SysmonShell();
        form.ClientSize = new Size(2560, 720);
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(1500);
        using (var sampler = new SystemSampler())
        {
            for (var i = 0; i < 12; i++)
            {
                var sample = sampler.Sample();
                var native = new JsonObject();
                foreach (var id in new[] { "sm-gross", "sm-breit", "sm-drei", "sm-hoch", "sm-mini", "sm-platten" })
                    native[id] = new JsonObject { ["sysmon"] = sample.DeepClone() };
                core.PostWebMessageAsJson(new JsonObject { ["type"] = "native", ["native"] = native }.ToJsonString());
                await Task.Delay(1000);
            }
        }
        await Shot("8-sysmon", 2560, 720);

        // Kalender in mehreren Kachelgroessen, mit erfundenen Terminen rund um heute
        reply = CalendarShell();
        await Navigate(core, "about:blank");
        frames.Clear();
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(9000);   // Shell wartet bis zu 8 s auf den Umzug alter Daten
        var calNative = new JsonObject();
        foreach (var id in new[] { "cal-breit", "cal-hoch", "cal-klein" }) calNative[id] = new JsonObject { ["calendar"] = CalendarFake() };
        calNative["cal-leer"] = new JsonObject { ["calendar"] = new JsonObject { ["accounts"] = 0, ["calendars"] = new JsonArray(), ["events"] = new JsonArray(), ["errors"] = new JsonArray() } };
        core.PostWebMessageAsJson(new JsonObject { ["type"] = "native", ["native"] = calNative }.ToJsonString());
        await Task.Delay(1200);
        await Shot("9-kalender", 2560, 720);
        // Seite 2 der hohen Kachel (Monat), Details eines Termins in der breiten
        foreach (var frame in frames.ToList())
        {
            try
            {
                await frame.ExecuteScriptAsync("""
                    if (window.Deck?.id === 'cal-hoch') document.getElementById('pager').scrollTo(0, 99999);
                    if (window.Deck?.id === 'cal-breit') document.querySelectorAll('#list .ev')[2]?.click();
                    """);
            }
            catch (Exception) { }   // Frame schon weg
        }
        await Task.Delay(1200);
        await Shot("9-kalender-seite2-details", 2560, 720);

        // Discord: Kanalliste mit Textkanaelen, Hinweise "an dich", Bild gross
        reply = DiscordShell();
        await Navigate(core, "about:blank");
        frames.Clear();
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(9000);
        var dcNative = new JsonObject();
        foreach (var id in new[] { "dc-liste", "dc-hinweise", "dc-bild" }) dcNative[id] = new JsonObject { ["discord"] = DiscordFake("1") };
        core.PostWebMessageAsJson(new JsonObject { ["type"] = "native", ["native"] = dcNative.DeepClone() }.ToJsonString());
        await Task.Delay(800);
        // Zweiter Stand: neue Nachrichten und eine Erwaehnung seit dem ersten Laden
        foreach (var id in new[] { "dc-liste", "dc-hinweise", "dc-bild" }) dcNative[id] = new JsonObject { ["discord"] = DiscordFake("2") };
        core.PostWebMessageAsJson(new JsonObject { ["type"] = "native", ["native"] = dcNative.DeepClone() }.ToJsonString());
        await Task.Delay(800);
        foreach (var frame in frames.ToList())
        {
            try
            {
                await frame.ExecuteScriptAsync("""
                    if (window.Deck?.id === 'dc-hinweise') document.getElementById('btnNotes').click();
                    if (window.Deck?.id === 'dc-bild') document.querySelector('.tab[data-view=voice]').click();
                    """);
            }
            catch (Exception) { }
        }
        await Task.Delay(1200);
        await Shot("10-discord", 2560, 720);
    }

    /// <summary>Shell-Konfiguration: Discord gross (Kanalliste), mit Hinweisliste und mit Bild in der Grossansicht.</summary>
    private static JsonObject DiscordShell() => new()
    {
        ["type"] = "config",
        ["config"] = JsonNode.Parse("""
            { "gap": 8, "radius": 18, "pages": 1, "background": "#20242c", "backgroundMode": "color", "widgets": [
              { "id": "dc-liste", "type": "discord", "x": 0, "y": 0, "w": 960, "h": 720, "settings": {} },
              { "id": "dc-hinweise", "type": "discord", "x": 960, "y": 0, "w": 800, "h": 720, "settings": {} },
              { "id": "dc-bild", "type": "discord", "x": 1760, "y": 0, "w": 800, "h": 720, "settings": {} } ] }
            """),
        ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["native"] = new JsonObject(),
    };

    /// <summary>Zustand wie DiscordService.State: Stand "1" = erstes Laden, "2" = danach neue Nachrichten.</summary>
    private static JsonObject DiscordFake(string stand) => JsonNode.Parse("""
        { "configured": true, "connected": true, "user": { "id": "1", "name": "Ich" }, "mute": false, "deaf": false,
          "channel": { "id": "c1", "name": "Private Talk", "guild": "Lounge", "guildId": "900" },
          "members": [{ "id": "2", "name": "Anna" }, { "id": "3", "name": "Bob" }],
          "guilds": [{ "id": "900", "name": "Lounge" }, { "id": "901", "name": "Gaming Crew" }, { "id": "902", "name": "Uni" }],
          "browse": { "guildId": "900", "channels": [
              { "id": "c1", "name": "Private Talk", "members": [{ "id": "2", "name": "Anna" }, { "id": "3", "name": "Bob" }] },
              { "id": "c2", "name": "Zocken", "members": [] } ],
            "text": [
              { "id": "501", "name": "allgemein", "loaded": true, "last": "10000000000000000STAND" },
              { "id": "502", "name": "ankuendigungen", "news": true, "loaded": true, "last": "10000000000000000001" },
              { "id": "503", "name": "clips-und-screenshots", "loaded": true, "last": "10000000000000000001", "mention": "1000000000000000000STAND" },
              { "id": "504", "name": "memes", "loaded": true, "last": "10000000000000000001" } ] },
          "notes": { "allowed": true, "list": [
              { "id": "m1", "channelId": "777", "guildId": null, "dm": true, "title": "Bob", "body": "Hast du heute Abend Zeit für eine Runde?", "time": "2026-12-07T19:42:00Z" },
              { "id": "m2", "channelId": "503", "guildId": "900", "dm": false, "title": "Anna (#clips-und-screenshots, Lounge)", "body": "@Ich schau dir den Clip an, das war dein Headshot 😄", "time": "2026-12-07T19:30:00Z" } ] },
          "conn": { "state": "VOICE_CONNECTED", "ping": 13 },
          "chat": { "open": true, "allowed": true, "channelId": "c1", "messages": [
              { "id": "5", "authorId": "2", "author": "Anna", "text": "Screenshots von gestern", "time": "2026-12-07T19:00:00Z",
                "images": ["https://deck.xeneon.example/widgets/discord/icon.svg", "https://deck.xeneon.example/widgets/clock/icon.svg"] },
              { "id": "6", "authorId": "3", "author": "Bob", "color": "#3498db", "text": "", "time": "2026-12-07T19:05:00Z", "parsed": [
                { "type": "mention", "roleName": "Squad", "colorString": "#e67e22", "content": [{ "type": "text", "content": "@Squad" }] },
                { "type": "text", "content": " heute 20 Uhr, Details in " },
                { "type": "channel", "channelType": 0, "iconType": "text", "content": [{ "type": "text", "content": "termine" }] },
                { "type": "text", "content": " – " },
                { "type": "strong", "content": [{ "type": "text", "content": "pünktlich" }] },
                { "type": "text", "content": " bitte " },
                { "type": "emoji", "surrogate": "🙏", "name": ":pray:" },
                { "type": "br" },
                { "type": "link", "target": "https://example.com/turnier", "content": [{ "type": "text", "content": "Turnierseite" }] },
                { "type": "text", "content": " · Code: " },
                { "type": "inlineCode", "content": "XENEON-42" } ] },
              { "id": "7", "authorId": "9", "author": "Troll", "text": "…", "time": "2026-12-07T19:06:00Z", "blocked": true } ] } }
        """.Replace("STAND", stand))!.AsObject();

    /// <summary>Shell-Konfiguration: Kalender breit (Monat daneben), hoch (Seiten), klein und ohne Konto.</summary>
    private static JsonObject CalendarShell() => new()
    {
        ["type"] = "config",
        ["config"] = JsonNode.Parse("""
            { "gap": 8, "radius": 18, "pages": 1, "background": "#20242c", "backgroundMode": "color", "widgets": [
              { "id": "cal-breit", "type": "calendar", "x": 0, "y": 0, "w": 1280, "h": 720, "settings": {} },
              { "id": "cal-hoch", "type": "calendar", "x": 1280, "y": 0, "w": 560, "h": 720, "settings": {} },
              { "id": "cal-klein", "type": "calendar", "x": 1840, "y": 0, "w": 720, "h": 360, "settings": { "showLocation": false } },
              { "id": "cal-leer", "type": "calendar", "x": 1840, "y": 360, "w": 720, "h": 360, "settings": {} } ] }
            """),
        ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["native"] = new JsonObject(),
    };

    /// <summary>Zustand wie CalendarService.WidgetState: drei Kalender, Termine von gestern bis in zwei Wochen.</summary>
    internal static JsonObject CalendarFake()
    {
        var today = DateTime.Today;
        var now = DateTime.Now;
        string T(DateTime d) => d.ToString("yyyy-MM-dd'T'HH:mm:ss");
        string D(DateTime d) => d.ToString("yyyy-MM-dd");
        var ev = new JsonArray();
        void Add(string cal, string title, DateTime s, DateTime e, bool allDay = false, string? loc = null, string? desc = null)
        {
            var o = new JsonObject { ["cal"] = cal, ["title"] = title, ["start"] = allDay ? D(s) : T(s), ["end"] = allDay ? D(e) : T(e) };
            if (allDay) o["allDay"] = true;
            if (loc != null) o["location"] = loc;
            if (desc != null) o["description"] = desc;
            ev.Add(o);
        }
        var h = new DateTime(now.Year, now.Month, now.Day, now.Hour, 0, 0);
        Add("a1-privat", "Geburtstag Oma", today, today.AddDays(1), true);
        Add("a1-arbeit", "Daily Stand-up", h.AddMinutes(-15), h.AddMinutes(15), loc: "Teams");
        Add("a1-privat", "Zahnarzt", h.AddMinutes(75), h.AddMinutes(120), loc: "Praxis Dr. Müller, Hauptstraße 12", desc: "Kontrolle und Reinigung.\nVersichertenkarte mitnehmen.");
        Add("a1-arbeit", "Projektbesprechung Xeneon Deck mit sehr langem Titel", h.AddHours(4), h.AddHours(5), loc: "Raum 3.14");
        Add("a1-privat", "Sport", today.AddDays(1).AddHours(18), today.AddDays(1).AddHours(19).AddMinutes(30), loc: "Fitnessstudio");
        Add("a1-arbeit", "Urlaub", today.AddDays(3), today.AddDays(8), true);
        Add("a1-privat", "Kino", today.AddDays(4).AddHours(20), today.AddDays(4).AddHours(22).AddMinutes(30), loc: "Cinemaxx");
        Add("b2-feiertage", "Feiertag", today.AddDays(6), today.AddDays(7), true);
        for (var i = 7; i < 40; i += 3) Add(i % 2 == 0 ? "a1-arbeit" : "a1-privat", i % 2 == 0 ? "Jour fixe" : "Yoga", today.AddDays(i).AddHours(9), today.AddDays(i).AddHours(10));
        return new JsonObject
        {
            ["accounts"] = 2,
            ["calendars"] = new JsonArray(
                new JsonObject { ["id"] = "a1-privat", ["name"] = "Privat", ["account"] = "iCloud", ["color"] = "#ff2968" },
                new JsonObject { ["id"] = "a1-arbeit", ["name"] = "Arbeit", ["account"] = "iCloud", ["color"] = "#1badf8" },
                new JsonObject { ["id"] = "b2-feiertage", ["name"] = "Feiertage", ["account"] = "Feiertage", ["color"] = "#5fd3a0" }),
            ["events"] = ev, ["errors"] = new JsonArray(), ["syncing"] = false, ["updated"] = T(now),
        };
    }

    /// <summary>Zustand wie CalendarService.SettingsState.</summary>
    private static JsonObject CalendarSettingsFake() => JsonNode.Parse("""
        { "syncing": false, "accounts": [
          { "id": "a1", "kind": "caldav", "name": "iCloud", "host": "caldav.icloud.com", "user": "ich@icloud.com", "error": null, "synced": "2026-12-07T10:00:00",
            "calendars": [ { "id": "a1-privat", "name": "Privat", "color": "#ff2968" }, { "id": "a1-arbeit", "name": "Arbeit", "color": "#1badf8" } ] },
          { "id": "b2", "kind": "ics", "name": "Feiertage", "host": "calendar.google.com", "user": "", "error": "Der Server antwortet nicht (calendar.google.com).", "synced": null,
            "calendars": [ { "id": "b2-feiertage", "name": "Feiertage", "color": null } ] } ] }
        """)!.AsObject();

    /// <summary>Shell-Konfiguration: System-Monitore in typischen Groessen, mit 1 bis 5 Bereichen und Seiten (sm-mini).</summary>
    private static JsonObject SysmonShell() => new()
    {
        ["type"] = "config",
        ["config"] = JsonNode.Parse("""
            { "gap": 8, "radius": 18, "pages": 1, "background": "#20242c", "backgroundMode": "color", "widgets": [
              { "id": "sm-gross", "type": "sysmon", "x": 0, "y": 0, "w": 1280, "h": 720, "settings": { "sections": ["cpu", "gpu", "ram", "net", "disks"] } },
              { "id": "sm-breit", "type": "sysmon", "x": 1280, "y": 0, "w": 1280, "h": 240, "settings": {} },
              { "id": "sm-drei", "type": "sysmon", "x": 1280, "y": 240, "w": 640, "h": 480, "settings": { "sections": ["gpu", "cpu", "ram"] } },
              { "id": "sm-hoch", "type": "sysmon", "x": 1920, "y": 240, "w": 320, "h": 480, "settings": { "sections": ["ram", "cpu"] } },
              { "id": "sm-mini", "type": "sysmon", "x": 2240, "y": 240, "w": 320, "h": 240, "settings": {} },
              { "id": "sm-platten", "type": "sysmon", "x": 2240, "y": 480, "w": 320, "h": 240, "settings": { "sections": ["disks"] } } ] }
            """),
        ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["native"] = new JsonObject(),
    };

    /// <summary>Typischer Zustand wie TrayApp.PushStateToSettings.</summary>
    private static JsonObject State() => new()
    {
        ["type"] = "state",
        ["config"] = JsonNode.Parse("""
            { "gap": 8, "radius": 18, "grid": 80, "pages": 2, "display": "auto", "blockMouse": true, "mouseButton": true,
              "backgroundMode": "wallpaper", "backgroundDim": 20, "backgroundBlur": 12,
              "widgets": [
                { "id": "clock-1", "type": "clock", "x": 0, "y": 0, "w": 560, "h": 360, "settings": {} },
                { "id": "we-1", "type": "weather", "x": 0, "y": 360, "w": 560, "h": 360, "settings": {} },
                { "id": "sp-1", "type": "spotify", "x": 560, "y": 0, "w": 800, "h": 720, "settings": {} },
                { "id": "yt-1", "type": "youtube", "x": 1360, "y": 0, "w": 720, "h": 720, "settings": {} },
                { "id": "tw-1", "type": "twitch", "x": 1360, "y": 0, "w": 720, "h": 720, "stack": "yt-1", "settings": {} },
                { "id": "dc-1", "type": "discord", "x": 0, "y": 0, "w": 800, "h": 720, "page": 1, "settings": {} },
                { "id": "eigen-1", "type": "zz-eigen", "x": 800, "y": 0, "w": 640, "h": 720, "page": 1, "settings": {} },
                { "id": "cal-1", "type": "calendar", "x": 1440, "y": 0, "w": 1120, "h": 720, "page": 1, "settings": { "calendars": ["b2-feiertage"] } } ],
              "reserved": [ { "id": "area-1", "name": "Stream Deck", "x": 2080, "y": 0, "w": 480, "h": 720 } ] }
            """),
        ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["screens"] = new JsonArray(
            new JsonObject { ["id"] = @"\\.\DISPLAY1", ["primary"] = true, ["x"] = 0, ["y"] = 0, ["w"] = 2560, ["h"] = 1440, ["looksLikeEdge"] = false },
            new JsonObject { ["id"] = @"\\.\DISPLAY2", ["primary"] = false, ["x"] = 0, ["y"] = 1440, ["w"] = 2560, ["h"] = 720, ["looksLikeEdge"] = true }),
        ["edgeScreen"] = @"\\.\DISPLAY2",
        ["autostart"] = true, ["taskbarAllDisplays"] = false, ["devMode"] = false,
        ["extensions"] = new JsonArray(new JsonObject { ["id"] = "abc", ["name"] = "uBlock Origin", ["hasOptions"] = true }),
        ["native"] = new JsonObject { ["cal-1"] = new JsonObject { ["calendar"] = CalendarSettingsFake() } }, ["version"] = "0.2.0", ["redirectUri"] = "http://127.0.0.1:8888/callback",
        ["widgetFolder"] = WidgetCatalog.UserDir,
        ["userWidgets"] = new JsonArray("zz-eigen"),
        ["widgetProblems"] = new JsonArray(new JsonObject
        {
            ["folder"] = "x", ["name"] = "wetter-alt", ["user"] = true,
            ["reason"] = "Keine index.html im Ordner. Jedes Widget braucht eine index.html neben der widget.json.",
        }),
    };

    private static string Unwrap(string json) => JsonNode.Parse(json) is JsonValue v && v.TryGetValue<string>(out var s) ? s : json;

    private static Task Navigate(CoreWebView2 core, string url)
    {
        var done = new TaskCompletionSource();
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= Handler; done.TrySetResult(); }
        core.NavigationCompleted += Handler;
        core.Navigate(url);
        return done.Task;
    }
}
