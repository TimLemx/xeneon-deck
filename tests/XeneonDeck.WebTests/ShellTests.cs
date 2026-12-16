using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using XeneonDeck.Widgets;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>1) Shell: Widgets auf eigener Origin, Dateien, Einstellungen und Theme, Spotify-Interpret, einheitliche Akzentfarbe. False, wenn Widgets fehlen.</summary>
internal static class ShellTests
{
    public static async Task<bool> RunAsync(TestHost t)
    {
        var core = t.Core;
        var config = t.Config;
        var manifests = t.Manifests;
        var widgetRequests = t.WidgetRequests;
        CoreWebView2Frame? Frame(string type) => t.Frame(type);

        // 1) Shell starten
        t.Frames.Clear();
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(4000);

        var srcs = await Eval(core, "JSON.stringify([...document.querySelectorAll('#stage iframe')].map(f => f.src))");
        Check(srcs.Contains("https://zz-eigen.widgets.xeneon.example/widgets/zz-eigen/index.html"), "Shell: eigenes Widget auf eigener Origin", srcs);
        var dom = await Eval(core, "(() => { try { return String(document.querySelector('#stage iframe').contentDocument); } catch (e) { return e.name; } })()");
        Check(dom is "SecurityError" or "null", "Shell kommt nicht an das DOM eines Widgets", dom);

        // In den Einstellungen gewaehlte Kachel wird auf dem Edge kurz umrandet; unbekannte Ids aendern nichts
        core.PostWebMessageAsJson("""{ "type": "highlight", "widgetId": "clock-1" }""");
        core.PostWebMessageAsJson("""{ "type": "highlight", "widgetId": "__proto__" }""");
        await Task.Delay(200);
        Check(await Eval(core, "String(document.querySelectorAll('.slot.hl').length)") == "1", "Shell: gewählte Kachel wird kurz markiert");

        await t.FindFramesAsync();

        foreach (var type in new[] { "youtube", "clock", "spotify", "zz-eigen" })
        {
            var f = Frame(type);
            Check(f != null, $"{type}: laeuft auf {WidgetCatalog.OriginOf(type)}");
        }
        if (Frame("clock") is not { } clock || Frame("youtube") is not { } yt || Frame("spotify") is not { } sp || Frame("zz-eigen") is not { } eigen) return false;

        // Ausgelagerte Dateien der mitgelieferten Widgets werden ueber die Widget-Origin geladen
        foreach (var (type, f) in new[] { ("youtube", yt), ("clock", clock), ("spotify", sp) })
        {
            var loaded = await Eval(f, "JSON.stringify(performance.getEntriesByType('resource').filter(e => /\\/(widget\\.js|style\\.css)$/.test(e.name)).map(e => e.name.split('/').pop() + ':' + e.responseStatus).sort())");
            Check(loaded == "[\"style.css:200\",\"widget.js:200\"]", $"{type}: style.css und widget.js geladen", loaded);
        }

        // Einstellungen, Theme, API-Version
        Check(await Eval(eigen, "Deck.id") == "eigen-1", "Eigenes Widget: Deck.id");
        Check(await Eval(eigen, "document.getElementById('title').textContent") == "Hallo Test", "Eigenes Widget: Einstellungen kommen an");
        Check(await Eval(clock, "String(Deck.version)") == WidgetCatalog.ApiVersion.ToString(), "Deck.version = WidgetCatalog.ApiVersion");
        Check(await Eval(clock, "getComputedStyle(document.documentElement).getPropertyValue('--text-color').trim()") == "#ff0000", "Theme: --text-color aus den Einstellungen");
        Check(await Eval(clock, "String(Deck.standalone)") == "false", "Widget erkennt die Shell");

        // Spotify: Interpret antippen bittet den Host, die Kuenstlerseite in der App zu oeffnen
        {
            // Die Spotify-API spielt ein Ersatz-fetch im Widget nach, der Verbindungscode ist erfunden
            await sp.ExecuteScriptAsync("""
                window.fetch = async (url) => {
                  const json = o => new Response(JSON.stringify(o), { status: 200, headers: { 'Content-Type': 'application/json' } });
                  if (url.includes('/api/token')) return json({ access_token: 'test', expires_in: 3600 });
                  if (url.includes('/me/player?')) return json({ is_playing: false, progress_ms: 0, item: { type: 'track', uri: 'spotify:track:test', name: 'Lied', duration_ms: 1000, album: { images: [] },
                    artists: [{ id: '0OdUWJ0sBjDrqHygGUXeCF', name: 'A' }, { id: '1vCWHaC5f2uS3yhpwWbIA6', name: 'B' }] } });
                  return new Response(null, { status: 204 });
                };
                """);
            var code = "SPW1." + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes("""{"c":"id","s":"geheim","r":"rt"}""")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var spCfg = config.DeepClone();
            spCfg["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "sp-1")!["settings"] = new JsonObject { ["spotifyCode"] = code };
            core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "config", ["config"] = spCfg, ["manifests"] = manifests.DeepClone(),
                ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
            }.ToJsonString());
            await Task.Delay(1200);
            widgetRequests.Clear();
            await sp.ExecuteScriptAsync("document.querySelectorAll('.artist-link')[1]?.click()");
            await Task.Delay(400);
            var open = widgetRequests.LastOrDefault()?["request"];
            var artistText = await Eval(sp, "document.getElementById('artist').textContent");
            Check(open?["type"]?.ToString() == "spotifyOpen" && open["kind"]?.ToString() == "artist" && open["id"]?.ToString() == "1vCWHaC5f2uS3yhpwWbIA6" && artistText == "A, B",
                "Spotify: Interpret antippen oeffnet seine Seite in Spotify", open?.ToJsonString() ?? "keine Anfrage, Interpret: " + artistText);
        }

        // Einheitliche Akzentfarbe (Allgemein): ersetzt den Standard, eine eigene Farbe des Widgets gewinnt
        {
            var accentCfg = config.DeepClone();
            accentCfg["accentColor"] = "#00ff00";
            accentCfg["radius"] = 20;
            accentCfg["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "yt-1")!["settings"] = new JsonObject { ["accentColor"] = "#123456" };
            accentCfg["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "yt-1")!["radius"] = 0;
            core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "config", ["config"] = accentCfg, ["manifests"] = manifests.DeepClone(),
                ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
            }.ToJsonString());
            await Task.Delay(600);
            const string accent = "getComputedStyle(document.documentElement).getPropertyValue('--accent-color').trim()";
            Check(await Eval(clock, accent) == "#00ff00", "Akzentfarbe: einheitliche Farbe aus „Allgemein“", await Eval(clock, accent));
            Check(await Eval(yt, accent) == "#123456", "Akzentfarbe: eigene Farbe des Widgets bleibt", await Eval(yt, accent));
            // Eckenradius: allgemein aus "radius", eine Kachel mit eigenem Wert (Rahmen und Kachel) weicht ab
            const string corners = "JSON.stringify(['/clock/', '/youtube/'].map(p => { const f = [...document.querySelectorAll('#stage iframe')].find(x => x.src.includes(p)); " +
                "return [f.closest('.slot').style.borderRadius, f.closest('.tile').style.borderRadius].map(r => parseFloat(r) > 0); }))";
            Check(await Eval(core, corners) == "[[true,true],[false,false]]", "Eckenradius: eigener Wert einer Kachel, sonst der allgemeine", await Eval(core, corners));
            core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
                ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
            }.ToJsonString());
            await Task.Delay(600);
            Check(await Eval(clock, accent) == "#7c9cff", "Akzentfarbe: ohne einheitliche Farbe wieder der Standard", await Eval(clock, accent));
        }

        // Lesbarkeit: auf hellem Hintergrund werden Kacheln mit Standard-Transparenz dichter, eigene Werte bleiben
        {
            async Task<double> Opacity(CoreWebView2Frame f) => double.Parse(await Eval(f, "getComputedStyle(document.documentElement).getPropertyValue('--bg-opacity').trim()"), System.Globalization.CultureInfo.InvariantCulture);
            async Task Show(Action<JsonNode> change, JsonObject? wallpaper)
            {
                var cfg = config.DeepClone();
                change(cfg);
                core.PostWebMessageAsJson(new JsonObject
                {
                    ["type"] = "config", ["config"] = cfg, ["manifests"] = manifests.DeepClone(), ["wallpaper"] = wallpaper,
                    ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
                }.ToJsonString());
                await Task.Delay(600);
            }
            static void White(JsonNode c) { c["backgroundMode"] = "color"; c["background"] = "#ffffff"; c["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "clock-1")!["settings"] = new JsonObject(); }
            static void Own(JsonNode c) { White(c); c["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "clock-1")!["settings"]!["transparency"] = 30; }

            await Show(White, null);
            Check(await Opacity(clock) >= .8, "Lesbarkeit: weißer Hintergrund, Kachel wird dichter", (await Opacity(clock)).ToString());
            await Show(Own, null);
            Check(await Opacity(clock) == .3, "Lesbarkeit: selbst eingestellte Transparenz bleibt", (await Opacity(clock)).ToString());

            // Bild links schwarz, rechts weiss, dreimal so hoch wie noetig: die Uhr (640–1280) liegt im Dunkeln
            JsonObject Split(bool whiteLeft) => new()
            {
                ["position"] = "fill", ["color"] = "#000000", ["url"] = "data:,", ["imgW"] = 2560, ["imgH"] = 2160,
                ["luma"] = new JsonObject { ["w"] = 2, ["h"] = 1, ["data"] = Convert.ToBase64String(whiteLeft ? [255, 0] : [0, 255]) },
            };
            static void Plain(JsonNode c) => c["widgets"]!.AsArray().First(x => x!["id"]!.ToString() == "clock-1")!["settings"] = new JsonObject();
            await Show(Plain, Split(whiteLeft: false));
            var dark = await Opacity(clock);
            await Show(Plain, Split(whiteLeft: true));
            var bright = await Opacity(clock);
            Check(dark == .45 && bright >= .8, "Lesbarkeit: es zählt die Helligkeit des Bildes unter der Kachel", dark + " / " + bright);
            await Show(_ => { }, null);
        }

        // Fenster andocken: Knoepfe der Leiste meldet das Widget dem Host (tapZones), auch nach Aus- und Einblenden der Leiste
        {
            async Task<string> Bar(bool? showBar)
            {
                var cfg = config.DeepClone();
                var settings = new JsonObject();
                if (showBar != null) settings["showBar"] = showBar;
                cfg["widgets"]!.AsArray().Add(new JsonObject { ["id"] = "win-1", ["type"] = "window", ["x"] = 0, ["y"] = 0, ["w"] = 640, ["h"] = 720, ["z"] = 5, ["settings"] = settings });
                t.ShellMessages.Clear();
                core.PostWebMessageAsJson(new JsonObject
                {
                    ["type"] = "config", ["config"] = cfg, ["manifests"] = manifests.DeepClone(),
                    ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
                    ["native"] = new JsonObject { ["win-1"] = new JsonObject { ["window"] = new JsonObject { ["docked"] = new JsonObject { ["title"] = "Test", ["process"] = "firefox" } } } },
                }.ToJsonString());
                await Task.Delay(1500);
                var zones = t.ShellMessages.LastOrDefault(m => m["type"]?.ToString() == "tapZones")?["zones"]?.AsArray();
                return zones == null ? "-" : string.Join(",", zones.Where(z => z?["widgetId"]?.ToString() == "win-1").Select(z => z!["id"]!.ToString()).Order());
            }
            var first = await Bar(null);
            Check(first == "btnRelease,btnSwitch", "Fenster andocken: Knöpfe der Leiste beim Host gemeldet", first);
            var off = await Bar(false);
            Check(off == "", "Fenster andocken: ohne Leiste keine Knöpfe", off);
            var again = await Bar(true);
            Check(again == "btnRelease,btnSwitch", "Fenster andocken: Leiste wieder an, Knöpfe wieder gemeldet", again);
            core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
                ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
            }.ToJsonString());
            await Task.Delay(600);
        }
        return true;
    }
}
