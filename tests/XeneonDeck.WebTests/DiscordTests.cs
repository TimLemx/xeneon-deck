using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>Discord-Widget mit nachgespieltem Host-Zustand: Chat, Links, Kanalliste, Hinweise, Startseite.</summary>
internal static class DiscordTests
{
    public static async Task RunAsync(TestHost t)
    {
        var core = t.Core;
        var widgetRequests = t.WidgetRequests;
        CoreWebView2Frame? Frame(string type) => t.Frame(type);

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
            void DcState(string last, string mention, string notes, string focus = "null", string channel = "Allgemein") => core.PostWebMessageAsJson(JsonNode.Parse("""
                { "type": "native", "native": { "dc-1": { "discord": {
                  "configured": true, "connected": true, "channel": { "id": "c1", "name": "CHANNEL", "guild": "Test", "guildId": "900" }, "members": [],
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
                """.Replace("LAST", last).Replace("MENTION", mention).Replace("NOTES", notes).Replace("FOCUS", focus).Replace("CHANNEL", channel))!.ToJsonString());
            Task<string> TextRows() => Eval(dc, "[...document.querySelectorAll('#chans .tc')].map(b => b.dataset.t + (b.classList.contains('new') ? '+neu' : '') + (b.classList.contains('ment') ? '+@' : '')).join(',')");
            DcState("10000000000000000001", "null", "[]");
            await Task.Delay(600);
            var dcRows = await TextRows();
            Check(dcRows == "501,502", "Discord: Textkanaele in der Kanalliste, beim ersten Laden nichts neu", dcRows);
            // Kopfzeile: kurzer Kanalname neben Reitern mit Text, langer Name macht die Reiter zu Symbolen statt abgeschnitten zu werden
            const string headState = "[document.body.classList.contains('tabs-compact'), getComputedStyle(document.querySelector('.tab span')).display !== 'none', (n => n.scrollWidth <= n.clientWidth + 1)(document.querySelector('#ch .chn'))].join()";
            var shortHead = await Eval(dc, headState);
            DcState("10000000000000000001", "null", "[]", channel: "Ein recht langer Sprachkanal fuer Spieleabende");
            await Task.Delay(600);
            var longHead = await Eval(dc, headState);
            // Ohne Symbol-Modus haette der Name weniger Platz
            var gained = await Eval(dc, "(() => { const n = document.querySelector('#ch .chn'), w = n.clientWidth; document.body.classList.remove('tabs-compact'); const before = n.clientWidth; document.body.classList.add('tabs-compact'); return String(w > before); })()");
            Check(shortHead == "false,true,true" && longHead.StartsWith("true,false,") && gained == "true",
                "Discord: langer Kanalname verdraengt die Reiter-Texte, kurzer laesst sie stehen", shortHead + " / " + longHead);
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

            // Langes Druecken: Teilnehmer zeigen statt beitreten; Bewegung (Scrollen) oeffnet nichts.
            // Timer laufen im unsichtbaren Testfenster gedrosselt (etwa 1 s), daher grosszuegig warten.
            static string Ptr(string type, int dy = 0) => "(() => { const b = document.querySelector('#home .hv[data-c=v1]'), r = b.getBoundingClientRect(); " +
                $"b.dispatchEvent(new PointerEvent('{type}', {{ bubbles: true, isPrimary: true, pointerId: 7, pointerType: 'touch', clientX: r.x + 20, clientY: r.y + 20 + {dy} }})); }})()";
            await dc.ExecuteScriptAsync(Ptr("pointerdown") + ";" + Ptr("pointermove", 30));
            await Task.Delay(1500);
            await dc.ExecuteScriptAsync(Ptr("pointerup", 30));
            Check(await Eval(dc, "String(document.getElementById('who').hidden)") == "true", "Discord-Startseite: Bewegung beim Druecken oeffnet keine Teilnehmerliste");
            widgetRequests.Clear();
            await dc.ExecuteScriptAsync(Ptr("pointerdown"));
            await Task.Delay(1500);
            await dc.ExecuteScriptAsync(Ptr("pointerup") + "; document.querySelector('#home .hv[data-c=v1]').click()");
            await Task.Delay(300);
            const string who = "document.getElementById('who').hidden + '|' + document.getElementById('whoHead').textContent + '|' + [...document.querySelectorAll('#whoList .wm')].map(m => m.textContent).join(',')";
            Check(await Eval(dc, who) == "false|TLoungeTest · 2 Personen|Anna,Cem" && !widgetRequests.Any(r => r["request"]?["cmd"]?.ToString() == "join")
                  && await Eval(dc, "document.querySelector('.tab.on').dataset.view") == "home",
                "Discord-Startseite: lange druecken zeigt die Teilnehmer und tritt nicht bei", await Eval(dc, who));
            core.PostWebMessageAsJson(JsonNode.Parse("""
                { "type": "native", "native": { "dc-1": { "discord": {
                  "configured": true, "connected": true, "channel": null, "members": [],
                  "guilds": [{ "id": "900", "name": "Test" }, { "id": "901", "name": "Zweiter" }],
                  "home": { "loading": false, "voice": [
                    { "id": "v2", "name": "Zocken", "guildId": "901", "guild": "Zweiter", "members": [{ "id": "u2", "name": "Bob" }] },
                    { "id": "v1", "name": "Lounge", "guildId": "900", "guild": "Test", "members": [{ "id": "u1", "name": "Anna" }] } ] } } } } }
                """)!.ToJsonString());
            await Task.Delay(500);
            Check(await Eval(dc, who) == "false|TLoungeTest · 1 Person|Anna", "Discord-Startseite: Teilnehmerliste folgt neuen Daten", await Eval(dc, who));
            await dc.ExecuteScriptAsync("document.getElementById('whoJoin').click()");
            await Task.Delay(300);
            Check(widgetRequests.LastOrDefault()?["request"]?["channelId"]?.ToString() == "v1" && await Eval(dc, "String(document.getElementById('who').hidden)") == "true",
                "Discord-Startseite: „Beitreten“ in der Teilnehmerliste tritt bei");

            // Server sortieren: lange druecken waehlt den Server; Ziehen auf einem anderen scrollt nur, nur der gewaehlte wird gezogen
            await dc.ExecuteScriptAsync("document.querySelector('.tab[data-view=channels]').click()");
            await Task.Delay(300);
            static string Gd(string g, string type, int dy = 0) => $"(() => {{ const b = document.querySelector('#guilds .gd[data-g=\"{g}\"]'), r = b.getBoundingClientRect(); " +
                $"b.dispatchEvent(new PointerEvent('{type}', {{ bubbles: true, isPrimary: true, pointerId: 9, pointerType: 'touch', clientX: r.x + 10, clientY: r.y + 10 + {dy} }})); }})()";
            await dc.ExecuteScriptAsync(Gd("900", "pointerdown"));
            await Task.Delay(1500);
            await dc.ExecuteScriptAsync(Gd("900", "pointerup"));
            const string sortState = "[document.getElementById('guilds').classList.contains('sortmode'), document.querySelector('#guilds .gd.picked')?.dataset.g, !!document.querySelector('#guilds .gd.drag')].join('|')";
            Check(await Eval(dc, sortState) == "true|900|false", "Discord: langes Drücken startet das Sortieren und wählt den Server", await Eval(dc, sortState));
            await dc.ExecuteScriptAsync(Gd("901", "pointerdown") + ";" + Gd("901", "pointermove", 30));
            var whileScroll = await Eval(dc, sortState);
            await dc.ExecuteScriptAsync(Gd("901", "pointerup", 30));
            Check(whileScroll == "true|900|false", "Discord: Ziehen auf einem nicht gewählten Server scrollt nur", whileScroll);
            await dc.ExecuteScriptAsync(Gd("901", "pointerdown") + ";" + Gd("901", "pointerup"));
            await dc.ExecuteScriptAsync(Gd("901", "pointerdown") + ";" + Gd("901", "pointermove", 30));
            var whileDrag = await Eval(dc, sortState);
            await dc.ExecuteScriptAsync(Gd("901", "pointerup", 30) + "; document.getElementById('sortDone').click()");
            Check(whileDrag == "true|901|true", "Discord: antippen wählt einen anderen Server, der dann gezogen wird", whileDrag);
            await dc.ExecuteScriptAsync("document.querySelector('.tab[data-view=home]').click()");
            await Task.Delay(300);

            widgetRequests.Clear();
            await dc.ExecuteScriptAsync("document.querySelector('#home .hv[data-c=v2]').click()");
            await Task.Delay(300);
            Check(widgetRequests.LastOrDefault()?["request"]?["channelId"]?.ToString() == "v2" && await Eval(dc, "document.querySelector('.tab.on').dataset.view") == "voice",
                "Discord-Startseite: Kanal antippen tritt bei");

            // Auflegen: ein normaler Tipp, ohne Halten
            widgetRequests.Clear();
            await dc.ExecuteScriptAsync("document.getElementById('btnLeave').click()");
            await Task.Delay(300);
            Check(widgetRequests.Any(r => r["request"]?["cmd"]?.ToString() == "leave"), "Discord: Tipp auf Auflegen legt auf");
            Check(await Eval(dc, "String(!document.getElementById('btnLeave').dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true })))") == "true",
                "Widgets: langes Drücken öffnet kein Rechtsklickmenü (deck.js)");
            // "Auflegen" ist im Sprachkanal immer da: nach geaenderter Akzentfarbe und trotz des frueheren Schalters "showLeave"
            var inChannel = JsonNode.Parse("""{ "dc-1": { "discord": { "configured": true, "connected": true, "channel": { "id": "v2", "name": "Zocken", "guild": "Zweiter" }, "members": [], "home": { "voice": [] } } } }""")!;
            var recolored = t.Config.DeepClone();
            recolored["widgets"]!.AsArray().First(w => w!["id"]!.ToString() == "dc-1")!["settings"] = new JsonObject { ["accentColor"] = "#ffcc00", ["showLeave"] = false };
            foreach (var config in new[] { t.Config, recolored })
            {
                core.PostWebMessageAsJson(new JsonObject
                {
                    ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = t.Manifests.DeepClone(),
                    ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = inChannel.DeepClone(),
                }.ToJsonString());
                await Task.Delay(500);
            }
            var leave = await Eval(dc, "(() => { const b = document.getElementById('btnLeave'), r = b.getBoundingClientRect(); return [getComputedStyle(document.documentElement).getPropertyValue('--accent-color').trim(), " +
                "r.width >= 56 && r.height >= 56 && r.bottom <= innerHeight && r.right <= innerWidth, getComputedStyle(b).backgroundColor].join('|'); })()");
            Check(leave == "#ffcc00|true|rgb(217, 54, 59)", "Discord: Auflegen ist im Sprachkanal immer sichtbar", leave);
            await MembersAfterChatAsync(core, dc);
            core.PostWebMessageAsJson("""{ "type": "native", "native": { "dc-1": { "discord": { "configured": true, "connected": true, "home": { "voice": [] } } } } }""");
            await dc.ExecuteScriptAsync("document.querySelector('.tab[data-view=home]').click()");
            await Task.Delay(400);
            var homeText = await Eval(dc, "document.getElementById('home').textContent");
            Check(homeText.Contains("niemand in einem Sprachkanal"), "Discord-Startseite: Hinweis, wenn niemand im Sprachkanal ist", homeText);
        }
        else Check(false, "Discord: laeuft auf eigener Origin");
    }

    /// <summary>Kommt jemand dazu, waehrend der Chat die Teilnehmer verdeckt, muessen sie nach dem Schliessen trotzdem in die Flaeche passen.</summary>
    private static async Task MembersAfterChatAsync(CoreWebView2 core, CoreWebView2Frame dc)
    {
        async Task State(int members, bool chat)
        {
            var list = new JsonArray();
            for (var i = 1; i <= members; i++) list.Add(new JsonObject { ["id"] = "u" + i, ["name"] = "Person " + i });
            core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "native",
                ["native"] = new JsonObject
                {
                    ["dc-1"] = new JsonObject
                    {
                        ["discord"] = new JsonObject
                        {
                            ["configured"] = true, ["connected"] = true, ["members"] = list,
                            ["channel"] = new JsonObject { ["id"] = "v2", ["name"] = "Zocken", ["guild"] = "Zweiter" },
                            ["chat"] = new JsonObject { ["open"] = chat, ["allowed"] = true, ["channelId"] = "v2", ["messages"] = new JsonArray() },
                        },
                    },
                },
            }.ToJsonString());
            await Task.Delay(600);
        }

        core.PostWebMessageAsJson("""{ "type": "showPage", "index": 2 }""");   // unsichtbare Kacheln messen nicht nach
        await Task.Delay(800);
        await State(1, chat: false);
        await State(1, chat: true);
        await State(5, chat: true);
        await State(5, chat: false);
        var s = await Eval(dc, """
            (() => { const b = document.getElementById('members'), p = b.getBoundingClientRect(), m = [...b.children].map(x => x.getBoundingClientRect());
              return m.length + '|' + (new Set(m.map(r => Math.round(r.left))).size > 1) + '|' + m.every(r => r.top >= p.top - 1 && r.bottom <= p.bottom + 1 && r.left >= p.left - 1 && r.right <= p.right + 1); })()
            """);
        Check(s == "5|true|true", "Discord: Teilnehmer passen in die Fläche, auch wenn jemand bei offenem Chat dazukam", s);
        core.PostWebMessageAsJson("""{ "type": "showPage", "index": 0 }""");
        await Task.Delay(800);
    }
}
