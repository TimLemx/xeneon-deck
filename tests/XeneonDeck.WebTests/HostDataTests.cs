using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>Host-Daten in Widgets: System-Monitor und Kalender (nur das zustaendige Widget bekommt sie).</summary>
internal static class HostDataTests
{
    public static async Task RunAsync(TestHost t)
    {
        var core = t.Core;
        var config = t.Config;
        var manifests = t.Manifests;
        var widgetRequests = t.WidgetRequests;
        var clock = t.Frame("clock")!;
        CoreWebView2Frame? Frame(string type) => t.Frame(type);

        // Uhr: Timer als zweite Seite, Punkte am Rand kommen aus Deck.pager
        Check(await Eval(clock, "String(document.querySelectorAll('.deck-dots.on > i').length)") == "2",
            "Uhr: Punkte zeigen zwei Seiten (Uhr und Timer)", await Eval(clock, "document.getElementById('pdots').outerHTML"));

        // Schrift auf Akzentflaechen (--deck-on-accent): dunkel auf hellem Akzent, hell auf dunklem
        const string onAccent = """
            (accent => { const r = document.documentElement.style, old = r.getPropertyValue('--accent-color');
              r.setProperty('--accent-color', accent);
              const d = document.createElement('div'); d.style.color = 'var(--deck-on-accent)'; document.body.append(d);
              const c = getComputedStyle(d).color; d.remove(); r.setProperty('--accent-color', old);
              const l = parseFloat((c.match(/oklch\(([\d.]+)/) || [])[1]);
              return isNaN(l) ? c : (l < .5 ? 'dunkel' : 'hell'); })
            """;
        Check(await Eval(clock, onAccent + "('#7c9cff') + '/' + " + onAccent + "('#5865f2')") == "dunkel/hell",
            "Schrift auf Akzent: dunkel auf hellem, hell auf dunklem Akzent", await Eval(clock, onAccent + "('#7c9cff')"));

        // YouTube: die Leiste passt in jeder Breite ab minSize, Knoepfe bleiben gross genug, breit fehlt nichts
        if (Frame("youtube") is { } yt)
        {
            const string barState = """
                (() => { const b = document.querySelector('.bar');
                  const small = [...b.querySelectorAll('.deck-btn')].filter(x => x.offsetParent && x.offsetWidth < 56).length;
                  return [b.scrollWidth <= b.clientWidth ? 'passt' : 'zu breit ' + b.scrollWidth + '>' + b.clientWidth,
                          'klein ' + small, 'stufe ' + b.classList.length].join(', '); })()
                """;
            var ytw = config["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "yt-1")!;
            foreach (var w in new[] { 2560, 1280, 480, 640 })   // zuletzt wieder die Ausgangsbreite
            {
                ytw["w"] = w;
                core.PostWebMessageAsJson(new JsonObject
                {
                    ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
                    ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
                }.ToJsonString());
                await Task.Delay(500);
                var s = await Eval(yt, barState);
                Check(s.StartsWith("passt, klein 0") && (w < 2560 || s.EndsWith("stufe 1")), $"YouTube: Leiste bei {w} px Breite vollstaendig", s);
            }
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
            var allDay = await Eval(cal, "(() => { const e = [...document.querySelectorAll('#list .ev')].find(e => e.textContent.includes('Geburtstag')); return !e.querySelector('.t') + '|' + e.querySelector('small').textContent; })()");
            Check(allDay == "true|ganztägig", "Kalender: ganztägig steht unter dem Titel statt in der Zeitspalte", allDay);
            Check(await Eval(cal, "String([...document.querySelectorAll('#list .t')].every(t => t.scrollWidth <= t.clientWidth))") == "true", "Kalender: Uhrzeiten passen in ihre Spalte");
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
    }
}
