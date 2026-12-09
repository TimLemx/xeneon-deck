using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace XeneonDeck.WebTests;

/// <summary>
/// Spielt den Host nach (virtuelle Hosts wie WebHost, Nachrichten wie TrayApp) und prueft Shell, deck.js,
/// Origin-Trennung der Widgets, eigene Widgets aus dem Benutzerordner und den Umzug alter localStorage-Daten.
/// Beruehrt weder die echte Konfiguration noch das echte WebView2-Profil.
/// </summary>
internal static class Program
{
    private const string Deck = "https://deck.xeneon.example";
    private static readonly List<string> Failures = [];

    private static void Check(bool ok, string what, string detail = "")
    {
        Console.WriteLine($"{(ok ? "OK    " : "FEHLER")} {what}{(ok || detail.Length == 0 ? "" : "  -> " + detail)}");
        if (!ok) Failures.Add(what);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var repo = FindRepo();
        var temp = Path.Combine(Path.GetTempPath(), "xeneon-deck-webtests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);

        // Ein eigenes Widget im (Test-)Benutzerordner, aus der Vorlage
        var user = Path.Combine(temp, "widgets");
        var own = Path.Combine(user, "zz-eigen");
        Directory.CreateDirectory(own);
        foreach (var f in Directory.GetFiles(Path.Combine(repo, "templates", "widget")))
            File.WriteAllText(Path.Combine(own, Path.GetFileName(f)), File.ReadAllText(f).Replace("__NAME__", "Eigenes"));

        WebHost.WebRoot = Path.Combine(repo, "web");
        WidgetCatalog.UserDir = user;

        // Notbremse: Haengt etwas (z. B. ein Dialog), nach 3 Minuten mit Fehler beenden statt ewig zu warten
        _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ =>
        {
            Console.WriteLine("FEHLER Zeitueberschreitung: Test haengt (Dialog? Navigation?)");
            Environment.Exit(99);
        });
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var form = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(-4000, -4000, 2560, 720), ShowInTaskbar = false };
        var web = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(web);
        form.Shown += async (_, _) =>
        {
            try
            {
                if (args.Length == 2 && args[0] == "--screenshots") await Screenshots.RunAsync(form, web, temp, args[1]);
                else await Run(web, temp);
            }
            catch (Exception ex) { Check(false, "Testlauf", ex.ToString()); }
            form.Close();
        };
        Application.Run(form);

        try { Directory.Delete(temp, true); } catch { }
        Console.WriteLine(Failures.Count == 0 ? "Alle Pruefungen bestanden." : $"{Failures.Count} Pruefung(en) fehlgeschlagen.");
        return Failures.Count;
    }

    private static async Task Run(WebView2 web, string temp)
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(temp, "profile"));
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;

        // Wie WebHost.InitAsync
        core.SetVirtualHostNameToFolderMapping(WebHost.Host, WebHost.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.AddWebResourceRequestedFilter("https://*." + WidgetCatalog.Domain + "/*", CoreWebView2WebResourceContext.All);
        core.AddWebResourceRequestedFilter("https://" + WidgetCatalog.LegacyHost + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = WebHost.WidgetResponse(env, new Uri(e.Request.Uri));

        var manifests = WidgetCatalog.Manifests;
        var config = JsonNode.Parse("""
            { "gap": 0, "pages": 3, "widgets": [
              { "id": "yt-1", "type": "youtube", "x": 0, "y": 0, "w": 640, "h": 720, "settings": {} },
              { "id": "clock-1", "type": "clock", "x": 640, "y": 0, "w": 640, "h": 720, "settings": { "textColor": "#ff0000" } },
              { "id": "sp-1", "type": "spotify", "x": 1280, "y": 0, "w": 640, "h": 720, "settings": {} },
              { "id": "eigen-1", "type": "zz-eigen", "x": 1920, "y": 0, "w": 640, "h": 720, "settings": { "title": "Hallo Test" } },
              { "id": "sm-1", "type": "sysmon", "x": 0, "y": 0, "w": 1280, "h": 720, "page": 1, "settings": {} },
              { "id": "cal-1", "type": "calendar", "x": 1280, "y": 0, "w": 1280, "h": 720, "page": 1, "settings": { "calendars": ["b2-feiertage"] } },
              { "id": "dc-1", "type": "discord", "x": 0, "y": 0, "w": 960, "h": 720, "page": 2, "settings": {} } ] }
            """)!;
        var hostMessages = new List<string>();
        var widgetRequests = new List<JsonObject>();
        var settingsMessages = new List<JsonObject>();
        var settingsMode = false;
        core.WebMessageReceived += (_, e) =>
        {
            var msg = JsonNode.Parse(e.WebMessageAsJson)!.AsObject();
            var type = msg["type"]?.ToString();
            hostMessages.Add(type ?? "");
            if (type == "widgetRequest") widgetRequests.Add(msg);
            if (settingsMode)
            {
                settingsMessages.Add(msg);
                if (type == "ready") core.PostWebMessageAsJson(SettingsState(config, manifests).ToJsonString());
                return;
            }
            if (type == "ready")
                core.PostWebMessageAsJson(new JsonObject
                {
                    ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
                    ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
                }.ToJsonString());
        };
        var frames = new List<CoreWebView2Frame>();
        core.FrameCreated += (_, e) => frames.Add(e.Frame);

        Check(manifests.ContainsKey("zz-eigen"), "Eigenes Widget aus dem Benutzerordner wird gefunden");

        // 1) Alte Daten anlegen: Shell-Origin (Stand v0) und gemeinsame Widget-Origin (Stand v1)
        await Navigate(core, Deck + "/shared/widget.css");
        await core.ExecuteScriptAsync("localStorage.clear(); localStorage.setItem('ytVolume','33'); localStorage.setItem('deck:storage-moved-v1','1');");
        await Navigate(core, "https://" + WidgetCatalog.LegacyHost + "/shared/migrate.html");
        await core.ExecuteScriptAsync("localStorage.clear(); localStorage.setItem('spw.rt.abc','TOKEN'); localStorage.setItem('deck:clock-1:foo','\"bar\"'); localStorage.setItem('deck:weg-1:x','1');");

        // 2) Shell starten
        frames.Clear();
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(7000);

        var shellStore = await Eval(core, "JSON.stringify(Object.keys(localStorage))");
        Check(shellStore == "[\"deck:storage-moved-v2\"]", "Shell: alte Daten entfernt, Umzug vermerkt", shellStore);
        var srcs = await Eval(core, "JSON.stringify([...document.querySelectorAll('#stage iframe')].map(f => f.src))");
        Check(srcs.Contains("https://zz-eigen.widgets.xeneon.example/widgets/zz-eigen/index.html"), "Shell: eigenes Widget auf eigener Origin", srcs);
        var dom = await Eval(core, "(() => { try { return String(document.querySelector('#stage iframe').contentDocument); } catch (e) { return e.name; } })()");
        Check(dom is "SecurityError" or "null", "Shell kommt nicht an das DOM eines Widgets", dom);

        var byOrigin = new Dictionary<string, CoreWebView2Frame>();
        foreach (var f in frames)
        {
            try { byOrigin[await Eval(f, "location.origin")] = f; } catch { }
        }
        CoreWebView2Frame? Frame(string type) => byOrigin.GetValueOrDefault(WidgetCatalog.OriginOf(type));

        foreach (var type in new[] { "youtube", "clock", "spotify", "zz-eigen" })
        {
            var f = Frame(type);
            Check(f != null, $"{type}: laeuft auf {WidgetCatalog.OriginOf(type)}");
        }
        if (Frame("clock") is not { } clock || Frame("youtube") is not { } yt || Frame("spotify") is not { } sp || Frame("zz-eigen") is not { } eigen) return;

        // Ausgelagerte Dateien der mitgelieferten Widgets werden ueber die Widget-Origin geladen
        foreach (var (type, f) in new[] { ("youtube", yt), ("clock", clock), ("spotify", sp) })
        {
            var loaded = await Eval(f, "JSON.stringify(performance.getEntriesByType('resource').filter(e => /\\/(widget\\.js|style\\.css)$/.test(e.name)).map(e => e.name.split('/').pop() + ':' + e.responseStatus).sort())");
            Check(loaded == "[\"style.css:200\",\"widget.js:200\"]", $"{type}: style.css und widget.js geladen", loaded);
        }

        // 3) Einstellungen, Theme, API-Version
        Check(await Eval(eigen, "Deck.id") == "eigen-1", "Eigenes Widget: Deck.id");
        Check(await Eval(eigen, "document.getElementById('title').textContent") == "Hallo Test", "Eigenes Widget: Einstellungen kommen an");
        Check(await Eval(clock, "String(Deck.version)") == WidgetCatalog.ApiVersion.ToString(), "Deck.version = WidgetCatalog.ApiVersion");
        Check(await Eval(clock, "getComputedStyle(document.documentElement).getPropertyValue('--text-color').trim()") == "#ff0000", "Theme: --text-color aus den Einstellungen");
        Check(await Eval(clock, "String(Deck.standalone)") == "false", "Widget erkennt die Shell");

        // Spotify: Interpret antippen bittet den Host, die Kuenstlerseite in der App zu oeffnen
        {
            widgetRequests.Clear();
            await sp.ExecuteScriptAsync("""
                renderArtists([{ kind: 'artist', id: '0OdUWJ0sBjDrqHygGUXeCF', name: 'A' }, { kind: 'artist', id: '1vCWHaC5f2uS3yhpwWbIA6', name: 'B' }]);
                document.querySelectorAll('.artist-link')[1].click();
                """);
            await Task.Delay(400);
            var open = widgetRequests.LastOrDefault()?["request"];
            var artistText = await Eval(sp, "document.getElementById('artist').textContent");
            Check(open?["type"]?.ToString() == "spotifyOpen" && open["kind"]?.ToString() == "artist" && open["id"]?.ToString() == "1vCWHaC5f2uS3yhpwWbIA6" && artistText == "A, B",
                "Spotify: Interpret antippen oeffnet seine Seite in Spotify", open?.ToJsonString() ?? "keine Anfrage");
            await sp.ExecuteScriptAsync("renderArtists([])");
        }

        // Einheitliche Akzentfarbe (Allgemein): ersetzt den Standard, eine eigene Farbe des Widgets gewinnt
        {
            var accentCfg = config.DeepClone();
            accentCfg["accentColor"] = "#00ff00";
            accentCfg["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "yt-1")!["settings"] = new JsonObject { ["accentColor"] = "#123456" };
            core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "config", ["config"] = accentCfg, ["manifests"] = manifests.DeepClone(),
                ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
            }.ToJsonString());
            await Task.Delay(600);
            const string accent = "getComputedStyle(document.documentElement).getPropertyValue('--accent-color').trim()";
            Check(await Eval(clock, accent) == "#00ff00", "Akzentfarbe: einheitliche Farbe aus „Allgemein“", await Eval(clock, accent));
            Check(await Eval(yt, accent) == "#123456", "Akzentfarbe: eigene Farbe des Widgets bleibt", await Eval(yt, accent));
            core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
                ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
            }.ToJsonString());
            await Task.Delay(600);
            Check(await Eval(clock, accent) == "#7c9cff", "Akzentfarbe: ohne einheitliche Farbe wieder der Standard", await Eval(clock, accent));
        }

        // System-Monitor: Host-Daten (data.sysmon) kommen ueber die Shell nur bei diesem Widget an
        if (Frame("sysmon") is { } sm)
        {
            const string smData = """
                { "type": "native", "native": { "sm-1": { "sysmon": {
                  "cpu": { "name": "Test-CPU", "load": 42, "cores": [10, 95], "mhz": 4600, "threads": 2 },
                  "gpu": { "name": "Test-GPU", "load": 7, "temp": 90 },
                  "ram": { "used": 8589934592, "total": 17179869184 }, "net": { "down": 1250000, "up": 0 }, "disks": [], "uptime": 3700 } } } }
                """;
            core.PostWebMessageAsJson(smData);
            await Task.Delay(800);
            var smText = await Eval(sm, "document.getElementById('pager').textContent.replace(/\\s+/g, ' ')");
            Check(smText.Contains("42") && smText.Contains("Test-GPU") && smText.Contains("10Mbit/s") && smText.Contains("1 h 1 min"),
                "System-Monitor: Werte vom Host werden angezeigt", smText);
            Check(await Eval(sm, "String(document.querySelectorAll('.cores i.warn').length + '/' + document.querySelectorAll('.fact.warn').length)") == "1/1",
                "System-Monitor: Warnfarbe ab Grenzwert (Kern 95 %, GPU 90 °C)");
            Check(await Eval(clock, "String(document.body.textContent.includes('Test-CPU'))") == "false", "Andere Widgets bekommen die Systemwerte nicht");

            // Anordnung (docs/DESIGN.md): Seiten mit Bereichen in gewaehlter Reihenfolge, jede Rasterzeile ganz gefuellt
            const string layout = """
                [...document.querySelectorAll('#pager > .grid')].map(g => {
                  const cells = +g.style.getPropertyValue('--cols') * +g.style.getPropertyValue('--rows');
                  const used = [...g.children].reduce((a, p) => a + +p.style.gridColumn.match(/\d+/)[0], 0);
                  return [...g.children].map(p => p.dataset.k).join(',') + (used === cells ? '' : '!leer');
                }).join('|') + (document.querySelector('.deck-dots.on') ? ' punkte' : '')
                """;
            Check(await Eval(sm, layout) == "cpu,gpu,ram,net", "System-Monitor: vier Bereiche auf einer Seite, kein leeres Feld", await Eval(sm, layout));
            async Task SysmonTile(int w, int h, JsonNode settings)
            {
                var smw = config["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "sm-1")!;
                smw["w"] = w; smw["h"] = h; smw["settings"] = settings;
                core.PostWebMessageAsJson(new JsonObject
                {
                    ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
                    ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
                }.ToJsonString());
                await Task.Delay(500);
                // Die Kachel liegt auf einer unsichtbaren Seite: dort drosselt Chromium den ResizeObserver.
                // Im Betrieb ordnet das Widget bei jeder Messung (jede Sekunde) ohnehin neu an.
                core.PostWebMessageAsJson(smData);
                await Task.Delay(500);
            }
            await SysmonTile(1280, 720, JsonNode.Parse("""{ "sections": ["gpu", "cpu", "ram"] }""")!);
            Check(await Eval(sm, layout) == "gpu,cpu,ram", "System-Monitor: drei Bereiche in eigener Reihenfolge, kein leeres Feld", await Eval(sm, layout));
            await SysmonTile(320, 240, JsonNode.Parse("""{ "sections": ["gpu", "cpu", "ram"] }""")!);
            Check(await Eval(sm, layout) == "gpu|cpu|ram punkte", "System-Monitor: kleine Kachel blaettert statt zu quetschen", await Eval(sm, layout));
            Check(await Eval(sm, "String(Math.min(...[...document.querySelectorAll('.fact span, .fact b, .label')].filter(e => e.offsetParent).map(e => parseFloat(getComputedStyle(e).fontSize))))") is var minFs
                  && double.TryParse(minFs, System.Globalization.CultureInfo.InvariantCulture, out var fs) && fs >= 16,
                "System-Monitor: keine Schrift unter 16 px", minFs);
            await SysmonTile(1280, 720, new JsonObject());
        }
        else Check(false, "System-Monitor: laeuft auf eigener Origin");

        // Kalender: Termine vom Host, ausgeblendete Kalender fehlen, Details per Antippen
        if (Frame("calendar") is { } cal)
        {
            core.PostWebMessageAsJson(new JsonObject { ["type"] = "native", ["native"] = new JsonObject { ["cal-1"] = new JsonObject { ["calendar"] = Screenshots.CalendarFake() } } }.ToJsonString());
            await Task.Delay(800);
            var calText = await Eval(cal, "document.getElementById('list').textContent");
            Check(calText.Contains("Zahnarzt") && calText.Contains("Heute") && calText.Contains("Urlaub"), "Kalender: Termine vom Host in der Liste", calText.Length > 200 ? calText[..200] : calText);
            Check(!(await Eval(cal, "document.body.textContent")).Contains("Feiertag"), "Kalender: im Widget ausgeblendeter Kalender fehlt");
            Check(await Eval(cal, "document.body.classList.contains('wide') + '/' + (document.getElementById('month').parentNode.id)") == "true/pgMain", "Kalender: breite Kachel zeigt den Monat neben der Liste");
            await cal.ExecuteScriptAsync("[...document.querySelectorAll('#list .ev')].find(e => e.textContent.includes('Zahnarzt')).click()");
            Check((await Eval(cal, "document.getElementById('sheet').hidden ? '' : document.getElementById('sheetBody').textContent")).Contains("Versichertenkarte"),
                "Kalender: Antippen zeigt die Details");
            widgetRequests.Clear();
            await cal.ExecuteScriptAsync("document.getElementById('btnReload').click()");
            await Task.Delay(300);
            var reload = widgetRequests.LastOrDefault()?["request"];
            Check(reload?["type"]?.ToString() == "calendarRefresh" && reload?["force"]?.GetValue<bool>() == true,
                "Kalender: Knopf Aktualisieren fragt sofortigen Abgleich an", reload?.ToJsonString() ?? "keine Anfrage");
            Check(await Eval(clock, "String(document.body.textContent.includes('Zahnarzt'))") == "false", "Andere Widgets bekommen die Termine nicht");
        }
        else Check(false, "Kalender: laeuft auf eigener Origin");

        // Discord: Links im Chat sind anklickbar und gehen als neues Fenster an den Host (WebHost oeffnet sie im Standardbrowser)
        if (Frame("discord") is { } dc)
        {
            var opened = new List<string>();
            void OnNewWindow(object? _, CoreWebView2NewWindowRequestedEventArgs e) { e.Handled = true; opened.Add(e.Uri); }
            core.NewWindowRequested += OnNewWindow;
            core.PostWebMessageAsJson(JsonNode.Parse("""
                { "type": "native", "native": { "dc-1": { "discord": {
                  "configured": true, "connected": true, "channel": { "id": "c1", "name": "Allgemein", "guild": "Test" }, "members": [],
                  "chat": { "open": true, "allowed": true, "channelId": "c1", "messages": [
                    { "id": "1", "authorId": "u1", "author": "Anna", "time": "2026-12-07T10:00:00Z",
                      "text": "Schau mal https://example.com/a_b?x=1&y=2. und [Doku](https://example.org/doku) und ||https://example.net/geheim||" } ] } } } } }
                """)!.ToJsonString());
            await Task.Delay(800);
            var hrefs = await Eval(dc, "JSON.stringify([...document.querySelectorAll('#chat a.url')].map(a => a.href + ' ' + a.target + ' ' + a.textContent))");
            Check(hrefs == "[\"https://example.com/a_b?x=1&y=2 _blank https://example.com/a_b?x=1&y=2\",\"https://example.org/doku _blank Doku\",\"https://example.net/geheim _blank https://example.net/geheim\"]",
                "Discord: Links im Chat werden zu Links (ohne Satzzeichen am Ende, auch [Text](Link))", hrefs);
            await dc.ExecuteScriptAsync("document.querySelector('#chat a.url').click()");
            await dc.ExecuteScriptAsync("document.querySelector('#chat .spo a.url').click()");
            await Task.Delay(800);
            Check(opened.Count == 1 && opened[0] == "https://example.com/a_b?x=1&y=2",
                "Discord: Link antippen oeffnet ihn ausserhalb, Link im Spoiler deckt erst nur auf", string.Join(", ", opened));
            core.NewWindowRequested -= OnNewWindow;

            // Textkanaele: beim ersten Laden gilt alles als gelesen, danach "neu" bzw. "@", Antippen oeffnet Discord
            void DcState(string last, string mention, string notes, string focus = "null") => core.PostWebMessageAsJson(JsonNode.Parse("""
                { "type": "native", "native": { "dc-1": { "discord": {
                  "configured": true, "connected": true, "channel": { "id": "c1", "name": "Allgemein", "guild": "Test", "guildId": "900" }, "members": [],
                  "guilds": [{ "id": "900", "name": "Test" }],
                  "browse": { "guildId": "900", "channels": [{ "id": "c1", "name": "Allgemein", "members": [] }], "text": [
                    { "id": "501", "name": "chat", "loaded": true, "last": "LAST", "mention": MENTION },
                    { "id": "502", "name": "ankuendigungen", "news": true, "loaded": true, "last": "7000" } ] },
                  "notes": { "allowed": true, "list": NOTES }, "focus": FOCUS, "conn": { "state": "VOICE_CONNECTED", "ping": 42 },
                  "chat": { "open": true, "allowed": true, "channelId": "c1", "messages": [
                    { "id": "2", "authorId": "u1", "author": "Anna", "text": "Bilder", "images": ["https://deck.xeneon.example/widgets/discord/icon.svg?1", "https://deck.xeneon.example/widgets/discord/icon.svg?2"] },
                    { "id": "3", "authorId": "u2", "author": "Bob", "text": "<@&1> roh", "parsed": [
                      { "type": "mention", "roleName": "Mods", "colorString": "#e91e63", "content": [{ "type": "text", "content": "@Mods" }] },
                      { "type": "text", "content": " in " },
                      { "type": "channel", "channelType": 0, "iconType": "text", "content": [{ "type": "text", "content": "regeln" }] },
                      { "type": "strong", "content": [{ "type": "text", "content": " fett" }] },
                      { "type": "link", "target": "https://example.com/", "content": [{ "type": "text", "content": " Seite" }] },
                      { "type": "emoji", "emojiId": "123", "name": ":pog:", "animated": false },
                      { "type": "neuerTyp", "content": [{ "type": "text", "content": " <b>unbekannt</b>" }] } ] },
                    { "id": "4", "authorId": "u3", "author": "Troll", "text": "geheim blockiert", "blocked": true } ] } } } } }
                """.Replace("LAST", last).Replace("MENTION", mention).Replace("NOTES", notes).Replace("FOCUS", focus))!.ToJsonString());
            Task<string> TextRows() => Eval(dc, "[...document.querySelectorAll('#chans .tc')].map(b => b.dataset.t + (b.classList.contains('new') ? '+neu' : '') + (b.classList.contains('ment') ? '+@' : '')).join(',')");
            DcState("10000000000000000001", "null", "[]");
            await Task.Delay(600);
            var dcRows = await TextRows();
            Check(dcRows == "501,502", "Discord: Textkanaele in der Kanalliste, beim ersten Laden nichts neu", dcRows);
            // Kopfzeile: kurzer Kanalname neben Reitern mit Text, langer Name macht die Reiter zu Symbolen statt abgeschnitten zu werden
            const string headState = "[document.body.classList.contains('tabs-compact'), getComputedStyle(document.querySelector('.tab span')).display !== 'none', (n => n.scrollWidth <= n.clientWidth + 1)(document.querySelector('#ch .chn'))].join()";
            var shortHead = await Eval(dc, headState);
            await dc.ExecuteScriptAsync("header('Ein recht langer Sprachkanal fuer Spieleabende', 'Test'); fitHeader();");
            var longHead = await Eval(dc, headState);
            // Ohne Symbol-Modus haette der Name weniger Platz
            var gained = await Eval(dc, "(() => { const n = document.querySelector('#ch .chn'), w = n.clientWidth; document.body.classList.remove('tabs-compact'); const before = n.clientWidth; fitHeader(); return String(w > before); })()");
            Check(shortHead == "false,true,true" && longHead.StartsWith("true,false,") && gained == "true",
                "Discord: langer Kanalname verdraengt die Reiter-Texte, kurzer laesst sie stehen", shortHead + " / " + longHead);
            await dc.ExecuteScriptAsync("header('Allgemein', 'Test'); fitHeader();");
            DcState("10000000000000000002", "\"10000000000000000002\"", "[]");
            await Task.Delay(600);
            dcRows = await TextRows();
            Check(dcRows == "501+neu+@,502", "Discord: neue Nachricht und Erwaehnung werden markiert (IDs ueber 2^53)", dcRows);
            widgetRequests.Clear();
            await dc.ExecuteScriptAsync("document.querySelector('#chans .tc[data-t=\"501\"]').click()");
            await Task.Delay(500);
            var open = widgetRequests.LastOrDefault()?["request"];
            Check(open?["cmd"]?.ToString() == "openText" && open["channelId"]?.ToString() == "501" && open["guildId"]?.ToString() == "900" && await TextRows() == "501,502",
                "Discord: Textkanal antippen oeffnet ihn in Discord und gilt als gelesen", open?.ToJsonString() ?? "keine Anfrage");
            // Zeigt Discord den Kanal im Vordergrund (Host meldet "focus"), gelten neue Nachrichten dort als gelesen
            DcState("10000000000000000003", "null", "[]", "\"501\"");
            await Task.Delay(600);
            DcState("10000000000000000003", "null", "[]");
            await Task.Delay(600);
            dcRows = await TextRows();
            Check(dcRows == "501,502", "Discord: in Discord offener Kanal gilt als gelesen", dcRows);

            // Hinweis "an dich" (Direktnachricht)
            DcState("10000000000000000002", "null", """[{ "id": "m9", "channelId": "777", "guildId": null, "dm": true, "title": "Bob", "body": "Hast du kurz Zeit?", "time": "2026-12-07T10:00:00Z" }]""");
            await Task.Delay(600);
            Check(await Eval(dc, "document.body.classList.contains('has-notes') + '/' + document.getElementById('notesCnt').textContent") == "true/1", "Discord: Direktnachricht zeigt den Hinweis mit Zaehler");
            await dc.ExecuteScriptAsync("document.getElementById('btnNotes').click(); document.querySelector('#nlist .nt').click()");
            await Task.Delay(500);
            open = widgetRequests.LastOrDefault()?["request"];
            Check(open?["cmd"]?.ToString() == "openText" && open["channelId"]?.ToString() == "777" && open["guildId"] == null,
                "Discord: Hinweis antippen oeffnet die Direktnachricht in Discord", open?.ToJsonString() ?? "keine Anfrage");

            // Discords Zerlegung (content_parsed): Rolle mit Farbe, Kanalname, fett, Link, Emoji, Unbekanntes als Text
            var parsedTx = await Eval(dc, "(() => { const tx = [...document.querySelectorAll('#chat .cm:not(.blocked) .tx')].find(t => t.textContent.includes('Mods')); return tx ? tx.innerHTML : 'fehlt'; })()");
            Check(parsedTx.Contains("<span class=\"men\" style=\"color:#e91e63;") && parsedTx.Contains("#regeln") && parsedTx.Contains("<b> fett</b>")
                  && parsedTx.Contains("href=\"https://example.com/\"") && parsedTx.Contains("cdn.discordapp.com/emojis/123.webp") && parsedTx.Contains("&lt;b&gt;unbekannt") && !parsedTx.Contains("roh"),
                "Discord: Nachricht nach Discords Zerlegung formatiert, Unbekanntes sicher als Text", parsedTx);
            // Blockierte Person: zugeklappt, Antippen zeigt sie
            var blk = await Eval(dc, "(() => { const b = document.querySelector('#chat .cm.blocked'); if (!b) return 'fehlt'; const d = () => getComputedStyle(b.querySelector('.blkc')).display; const before = d(); b.querySelector('.blkb').click(); return before + '/' + d(); })()");
            Check(blk == "none/block", "Discord: Nachricht einer blockierten Person zugeklappt, Antippen zeigt sie", blk);
            Check(await Eval(dc, "document.getElementById('ping').textContent + '/' + document.getElementById('ping').className") == "42 ms/ping good", "Discord: Ping der Sprachverbindung im Kopf");

            // Bilder gross ansehen
            await dc.ExecuteScriptAsync("document.querySelector('#chat .pics img').click()");
            var lbState = await Eval(dc, "document.getElementById('lb').hidden + '/' + document.getElementById('lbCnt').textContent");
            await dc.ExecuteScriptAsync("document.getElementById('lbNext').click()");
            var lbNext = await Eval(dc, "document.getElementById('lbCnt').textContent + '/' + document.getElementById('lbImg').src.slice(-1)");
            await dc.ExecuteScriptAsync("document.getElementById('lbClose').click()");
            Check(lbState == "false/1 / 2" && lbNext == "2 / 2/2" && await Eval(dc, "String(document.getElementById('lb').hidden)") == "true",
                "Discord: Bild antippen zeigt es gross, weiterblaettern, schliessen", lbState + " | " + lbNext);

            // Startseite: belegte Sprachkanaele aller Server, Antippen tritt bei
            await dc.ExecuteScriptAsync("document.querySelector('.tab[data-view=voice]').click()");
            widgetRequests.Clear();
            await dc.ExecuteScriptAsync("document.querySelector('.tab[data-view=home]').click()");
            await Task.Delay(300);
            Check(widgetRequests.Any(r => r["request"]?["cmd"]?.ToString() == "home"), "Discord-Startseite: fragt beim Oeffnen nach belegten Sprachkanaelen");
            core.PostWebMessageAsJson(JsonNode.Parse("""
                { "type": "native", "native": { "dc-1": { "discord": {
                  "configured": true, "connected": true, "channel": null, "members": [],
                  "guilds": [{ "id": "900", "name": "Test" }, { "id": "901", "name": "Zweiter" }],
                  "home": { "loading": false, "voice": [
                    { "id": "v2", "name": "Zocken", "guildId": "901", "guild": "Zweiter", "members": [{ "id": "u2", "name": "Bob" }] },
                    { "id": "v1", "name": "Lounge", "guildId": "900", "guild": "Test", "members": [{ "id": "u1", "name": "Anna" }, { "id": "u3", "name": "Cem" }] } ] } } } } }
                """)!.ToJsonString());
            await Task.Delay(500);
            const string homeRows = "[...document.querySelectorAll('#home .hv')].map(b => b.dataset.c + ':' + b.querySelectorAll('.ppl img').length + ':' + b.querySelector('.gn').textContent).join(',')";
            Check(await Eval(dc, homeRows) == "v1:2:Test · Anna, Cem,v2:1:Zweiter · Bob",
                "Discord-Startseite: belegte Kanaele in Server-Reihenfolge mit Server und Namen", await Eval(dc, homeRows));
            widgetRequests.Clear();
            await dc.ExecuteScriptAsync("document.querySelector('#home .hv[data-c=v2]').click()");
            await Task.Delay(300);
            Check(widgetRequests.LastOrDefault()?["request"]?["channelId"]?.ToString() == "v2" && await Eval(dc, "document.querySelector('.tab.on').dataset.view") == "voice",
                "Discord-Startseite: Kanal antippen tritt bei");
            core.PostWebMessageAsJson("""{ "type": "native", "native": { "dc-1": { "discord": { "configured": true, "connected": true, "home": { "voice": [] } } } } }""");
            await dc.ExecuteScriptAsync("document.querySelector('.tab[data-view=home]').click()");
            await Task.Delay(400);
            var homeText = await Eval(dc, "document.getElementById('home').textContent");
            Check(homeText.Contains("niemand in einem Sprachkanal"), "Discord-Startseite: Hinweis, wenn niemand im Sprachkanal ist", homeText);
        }
        else Check(false, "Discord: laeuft auf eigener Origin");

        // 4) Umzug: jede Origin hat nur ihre Daten
        string Keys(string json) => json;
        var ytKeys = Keys(await Eval(yt, "JSON.stringify(Object.keys(localStorage).sort())"));
        var spKeys = Keys(await Eval(sp, "JSON.stringify(Object.keys(localStorage).sort())"));
        var clKeys = Keys(await Eval(clock, "JSON.stringify(Object.keys(localStorage).sort())"));
        Check(ytKeys.Contains("ytVolume") && !ytKeys.Contains("spw."), "Umzug: YouTube-Lautstaerke bei youtube, kein Spotify-Token", ytKeys);
        Check(await Eval(sp, "localStorage.getItem('spw.rt.abc')") == "TOKEN", "Umzug: Spotify-Token bei spotify", spKeys);
        Check(clKeys.Contains("deck:clock-1:foo") && !clKeys.Contains("spw.") && !clKeys.Contains("weg-1"), "Umzug: Instanzdaten bei clock, nichts Fremdes", clKeys);
        Check(await Eval(yt, "String(Deck.load('volume', 0, 'ytVolume'))") == "33", "YouTube liest die alte Lautstaerke");

        // 5) Angriffe aus einem Widget (clock) heraus
        await clock.ExecuteScriptAsync("""
            window.__r = { fetch: 'offen', export: 'keine Antwort', ready: 'keine Nachricht', host: 'kein chrome.webview' };
            fetch('/widgets/youtube/index.html').then(r => window.__r.fetch = r.status, e => window.__r.fetch = 'fehler');
            addEventListener('message', e => {
              if (e.data && e.data.type === 'deck:migrate-items') window.__r.export = 'DATEN: ' + JSON.stringify(e.data.items);
              if (e.data && e.data.type === 'deck:ready') window.__r.ready = 'deck:ready von ' + e.origin;
            });
            const m = document.createElement('iframe');
            m.src = 'https://spotify.widgets.xeneon.example/shared/migrate.html';
            m.onload = () => m.contentWindow.postMessage({ type: 'deck:migrate-export' }, '*');
            document.body.appendChild(m);
            const w = document.createElement('iframe');
            w.src = 'https://youtube.widgets.xeneon.example/widgets/youtube/index.html';
            document.body.appendChild(w);
            try { if (window.chrome && chrome.webview) { chrome.webview.postMessage({ type: 'angriff' }); window.__r.host = 'gesendet'; } } catch (e) { }
            """);
        await Task.Delay(3000);
        var r = JsonNode.Parse(await Eval(clock, "JSON.stringify(window.__r)"))!;
        Check(r["fetch"]?.ToString() == "404", "Widget kann Dateien eines anderen Widgets nicht laden", r["fetch"]?.ToString() ?? "");
        Check(r["export"]?.ToString() == "keine Antwort", "Widget kann fremde Daten nicht ueber migrate.html auslesen", r["export"]?.ToString() ?? "");
        Check(r["ready"]?.ToString() == "keine Nachricht", "Eingebettetes fremdes Widget spricht nicht mit dem Einbettenden", r["ready"]?.ToString() ?? "");
        Check(!hostMessages.Contains("angriff"), "Host nimmt keine Nachrichten aus Widgets an");

        // 6) Alte gemeinsame Origin ist leer
        await Navigate(core, "https://" + WidgetCatalog.LegacyHost + "/shared/migrate.html");
        var legacy = await Eval(core, "String(localStorage.length)");
        Check(legacy == "0", "Alte gemeinsame Widget-Origin geleert", legacy);

        // 7) Einstellungen: eigene Widgets, nicht geladene Widgets, Entfernen
        settingsMode = true;
        // confirm("... loeschen?") bestaetigen. Ohne das Abschalten der Standard-Dialoge oeffnet WebView2 ein echtes
        // (hier unsichtbares) Fenster und der Test haengt.
        core.Settings.AreDefaultScriptDialogsEnabled = false;
        core.ScriptDialogOpening += (_, e) => e.Accept();
        await Navigate(core, Deck + "/settings/index.html");
        await Task.Delay(1500);
        var general = await Eval(core, "document.getElementById('general').textContent");
        Check(general.Contains("Eigenes") && general.Contains("Kaputt") && general.Contains("index.html fehlt."),
            "Einstellungen: eigene und nicht geladene Widgets mit Grund", general.Length > 300 ? general[..300] : general);
        var status = await Eval(core, "document.getElementById('status').textContent");
        Check(status.Contains("1 Widget nicht geladen"), "Einstellungen: Hinweis in der Statuszeile", status);
        Check(await Eval(core, "String(document.getElementById('viewGeneral').hidden && !document.getElementById('btnRemove').hidden)") == "true",
            "Einstellungen: Start in „Layout“, Entfernen-Knopf beim gewählten Element");
        await core.ExecuteScriptAsync("document.querySelector('#status [data-goto]').click()");
        Check(await Eval(core, "String(document.getElementById('viewLayout').hidden && !document.getElementById('viewGeneral').hidden && " +
            "document.querySelector('#tabs .on').dataset.view)") == "general", "Warnung in der Statuszeile führt zu „Allgemein“");
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"layout\"]').click()");
        Check(await Eval(core, "String(!document.getElementById('viewLayout').hidden)") == "true", "Reiter zurück zu „Layout“");

        // Einheitliche Akzentfarbe: Schalter unter „Allgemein“, im Widget „Einheitlich“ oder eigene Farbe
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"general\"]').click(); document.getElementById('gAccentOn').click()");
        await Task.Delay(300);
        var accentOn = settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["accentColor"]?.ToString();
        Check(accentOn == "#7c9cff" && await Eval(core, "String(!!document.getElementById('gAccent'))") == "true",
            "Allgemein: einheitliche Akzentfarbe einschalten", accentOn ?? "");
        await core.ExecuteScriptAsync("""
            const a = document.getElementById('gAccent'); a.value = '#00ff00'; a.dispatchEvent(new Event('input', { bubbles: true }));
            document.querySelector('#tabs [data-view=layout]').click(); document.querySelector('#items [data-id=clock-1]')?.click();
            """);
        await Task.Delay(300);
        const string clockAccent = "(() => { const i = document.querySelector('#inspector [data-prop=accentColor]'); return i.value + '|' + i.closest('.row').textContent; })()";
        Check(await Eval(core, clockAccent) == "#00ff00|AkzentfarbeEinheitlich (Allgemein)", "Widget: Akzentfarbe „Einheitlich“", await Eval(core, clockAccent));
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("""
            const i = document.querySelector('#inspector [data-prop=accentColor]'); i.value = '#ff00ff';
            i.dispatchEvent(new Event('input', { bubbles: true })); i.dispatchEvent(new Event('change', { bubbles: true }));
            """);
        await Task.Delay(300);
        Check((await Eval(core, clockAccent)).StartsWith("#ff00ff|AkzentfarbeEigene Farbe"), "Widget: eigene Akzentfarbe bleibt möglich", await Eval(core, clockAccent));
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"general\"]').click()");
        Check((await Eval(core, "document.getElementById('general').textContent")).Contains("1 Widget hat eine eigene Farbe"), "Allgemein: Hinweis auf Widgets mit eigener Farbe");
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=layout]').click(); document.querySelector('#inspector [data-accent-reset]').click()");
        await Task.Delay(300);
        var clockSettings = settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["widgets"]?.AsArray()
            .First(w => w?["id"]?.ToString() == "clock-1")?["settings"]?.AsObject();
        Check(clockSettings != null && !clockSettings.ContainsKey("accentColor") && (await Eval(core, clockAccent)).StartsWith("#00ff00|"),
            "Widget: „Einheitlich“ entfernt die eigene Farbe", clockSettings?.ToJsonString() ?? "");
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"general\"]').click(); document.getElementById('gAccentOn').click(); document.querySelector('#tabs [data-view=layout]').click()");
        await Task.Delay(300);
        Check(settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["accentColor"] == null, "Allgemein: einheitliche Akzentfarbe ausschalten");
        await core.ExecuteScriptAsync("document.getElementById('btnAdd').click()");
        var menu = await Eval(core, "document.getElementById('addList').innerHTML");
        Check(menu.Contains("class=\"tag\">eigenes") && menu.Contains("menu-note"), "„+ Widget“: eigenes markiert, Hinweis auf nicht geladene");
        Check(menu.Contains("https://zz-eigen.widgets.xeneon.example/widgets/zz-eigen/icon.svg"), "„+ Widget“: Symbol eines eigenen Widgets von seiner Origin");

        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.querySelector('[data-remove-widget=\"zz-eigen\"]').click()");
        await Task.Delay(300);
        var remove = settingsMessages.FirstOrDefault(m => m["type"]?.ToString() == "removeWidget");
        Check(remove?["widgetType"]?.ToString() == "zz-eigen", "Entfernen fragt nach und schickt removeWidget");
        core.PostWebMessageAsJson("""{ "type": "widgetResult", "ok": true, "text": "„zz-eigen“ wurde entfernt.", "widgetType": "zz-eigen" }""");
        await Task.Delay(800);
        var saved = settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig");
        var ids = saved?["config"]?["widgets"]?.AsArray().Select(w => w?["id"]?.ToString()).ToList() ?? [];
        Check(saved != null && !ids.Contains("eigen-1") && ids.Contains("clock-1"), "Nach dem Entfernen verschwinden nur seine Kacheln", string.Join(",", ids));

        core.PostWebMessageAsJson("""{ "type": "widgetResult", "ok": true, "text": "„Uhr“ wurde installiert.", "widgetType": "clock" }""");
        await Task.Delay(300);
        var msgHtml = await Eval(core, "(document.querySelector('.widget-msg') || {}).outerHTML || ''");
        Check(msgHtml.Contains("installiert") && msgHtml.Contains("data-add-widget=\"clock\""), "Nach der Installation: Meldung mit „Zum Layout hinzufügen“", msgHtml);
        core.PostWebMessageAsJson("""{ "type": "widgetResult", "ok": false, "text": "Die Datei ist keine gültige ZIP-Datei." }""");
        await Task.Delay(300);
        Check((await Eval(core, "(document.querySelector('.widget-msg.err') || {}).textContent || ''")).Contains("keine gültige ZIP"), "Fehler bei der Installation wird angezeigt");

        // Kalender-Konten: Haken je Widget, Verbinden schickt die Daten einmal, Formular vergisst das Passwort
        core.PostWebMessageAsJson(new JsonObject { ["type"] = "native", ["native"] = new JsonObject { ["cal-1"] = new JsonObject { ["calendar"] = JsonNode.Parse("""
            { "accounts": [ { "id": "a1", "kind": "caldav", "name": "iCloud", "host": "caldav.icloud.com", "user": "ich@icloud.com",
              "calendars": [ { "id": "a1-privat", "name": "Privat", "color": "#ff2968" }, { "id": "b2-feiertage", "name": "Feiertage" } ] } ] }
            """) } } }.ToJsonString());
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=layout]').click(); document.querySelector('#pages [data-page=\"1\"]')?.click(); document.querySelector('#items [data-id=cal-1]')?.click()");
        await Task.Delay(300);
        Check(await Eval(core, "[...document.querySelectorAll('[data-cal-show]')].map(c => c.dataset.calShow + (c.checked ? '+' : '-')).join(',')") == "a1-privat+,b2-feiertage-",
            "Kalender-Box: Haken zeigen die Auswahl dieses Widgets");
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.querySelector('[data-cal-show=b2-feiertage]').click(); document.querySelector('[data-cal-show=a1-privat]').click()");
        await Task.Delay(400);
        var hiddenCals = settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["widgets"]?.AsArray()
            .First(w => w?["id"]?.ToString() == "cal-1")?["settings"]?["calendars"]?.ToJsonString();
        Check(hiddenCals == """["a1-privat"]""", "Kalender-Box: Haken speichern die ausgeblendeten Kalender", hiddenCals ?? "");
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("""
            document.getElementById('calAdd').click();
            const set = (id, v) => { const e = document.getElementById(id); e.value = v; e.dispatchEvent(new Event('input', { bubbles: true })); };
            set('calUser', 'ich@icloud.com'); set('calPass', 'abcd-efgh-ijkl-mnop');
            document.getElementById('calConnect').click();
            """);
        await Task.Delay(300);
        var add = settingsMessages.FirstOrDefault(m => m["type"]?.ToString() == "calendarAdd");
        Check(add?["kind"]?.ToString() == "caldav" && add?["url"]?.ToString() == "https://caldav.icloud.com" && add?["password"]?.ToString() == "abcd-efgh-ijkl-mnop",
            "Kalender-Box: iCloud verbindet per CalDAV mit app-spezifischem Passwort", add?.ToJsonString() ?? "");
        core.PostWebMessageAsJson("""{ "type": "calendarResult", "ok": false, "error": "Benutzername oder Passwort falsch." }""");
        await Task.Delay(300);
        Check(await Eval(core, "(document.getElementById('calPass') || {}).value ?? 'weg'") is "" or "weg" &&
              (await Eval(core, "document.querySelector('.cal-box').textContent")).Contains("Passwort falsch"),
            "Kalender-Box: Fehler wird angezeigt, Passwort steht nicht mehr im Formular");

        // Eigenschaft list (System-Monitor „Bereiche“): Reihenfolge per Pfeil, Ausschalten per Schalter
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"layout\"]').click(); document.querySelector('#items [data-id=\"sm-1\"]')?.click()");
        await Task.Delay(300);
        const string rows = "[...document.querySelectorAll('.plist .pl-row')].map(r => r.dataset.val + (r.querySelector('input').checked ? '' : '-')).join(',')";
        Check(await Eval(core, rows) == "cpu,gpu,ram,net,disks-", "Liste: eingeschaltete Einträge oben, Standardreihenfolge", await Eval(core, rows));
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.querySelector('.pl-row[data-val=\"gpu\"] [data-list-move=\"-1\"]').click(); document.querySelector('.pl-row[data-val=\"ram\"] input').click()");
        await Task.Delay(500);
        var sections = settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["widgets"]?.AsArray()
            .First(w => w?["id"]?.ToString() == "sm-1")?["settings"]?["sections"]?.ToJsonString();
        Check(sections == """["gpu","cpu","net"]""", "Liste: gespeichert wird die Reihenfolge der eingeschalteten Einträge", sections ?? "");
    }

    /// <summary>Zustand wie TrayApp.PushStateToSettings, mit einem eigenen und einem nicht geladenen Widget.</summary>
    private static JsonObject SettingsState(JsonNode config, JsonObject manifests) => new()
    {
        ["type"] = "state", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["screens"] = new JsonArray(), ["edgeScreen"] = null, ["extensions"] = new JsonArray(), ["native"] = new JsonObject(),
        ["version"] = "test", ["widgetFolder"] = WidgetCatalog.UserDir,
        ["userWidgets"] = new JsonArray("zz-eigen"),
        ["widgetProblems"] = new JsonArray(new JsonObject { ["folder"] = "x", ["name"] = "Kaputt", ["reason"] = "index.html fehlt.", ["user"] = true }),
    };

    private static async Task<string> Eval(CoreWebView2 core, string js) => Unwrap(await core.ExecuteScriptAsync(js));
    private static async Task<string> Eval(CoreWebView2Frame frame, string js) => Unwrap(await frame.ExecuteScriptAsync(js));
    private static string Unwrap(string json) => JsonNode.Parse(json) is JsonValue v && v.TryGetValue<string>(out var s) ? s : json;

    private static Task Navigate(CoreWebView2 core, string url)
    {
        var done = new TaskCompletionSource();
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= Handler; done.TrySetResult(); }
        core.NavigationCompleted += Handler;
        core.Navigate(url);
        return done.Task;
    }

    private static string FindRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (dir.GetFiles("XeneonDeck.sln").Length > 0) return dir.FullName;
        throw new InvalidOperationException("XeneonDeck.sln nicht gefunden");
    }
}
