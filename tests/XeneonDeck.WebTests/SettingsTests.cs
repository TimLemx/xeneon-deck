using System.Text.Json.Nodes;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>4) Einstellungsseite mit nachgespieltem Host-Zustand (HostState.ForSettings).</summary>
internal static class SettingsTests
{
    public static async Task RunAsync(TestHost t)
    {
        var core = t.Core;
        var config = t.Config;
        var settingsMessages = t.SettingsMessages;

        // 4) Einstellungen: eigene Widgets, nicht geladene Widgets, Entfernen
        t.SettingsMode = true;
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

        // Tastatur: Fokus auf ein Element der Liste waehlt es aus und bleibt dort; Menue-Taste oeffnet das Kontextmenue am Element
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=clock-1]').focus()");
        await Task.Delay(200);
        Check(settingsMessages.Any(m => m["type"]?.ToString() == "highlight" && m["widgetId"]?.ToString() == "clock-1"),
            "Einstellungen: Auswahl markiert die Kachel auf dem Edge (highlight)");
        Check(await Eval(core, "document.querySelector('#items .item.selected')?.dataset.id + '|' + document.activeElement?.dataset?.id") == "clock-1|clock-1",
            "Einstellungen: Tab-Fokus wählt das Element aus, der Fokus bleibt");
        await core.ExecuteScriptAsync("document.activeElement.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true }))");
        Check(await Eval(core, "(() => { const m = document.querySelector('.menu.ctx'), r = document.querySelector('#items [data-id=clock-1]').getBoundingClientRect(); " +
              "return m.style.display + '|' + (Math.abs(parseFloat(m.style.top) - r.top) < 60); })()") == "block|true",
            "Einstellungen: Kontextmenü per Tastatur öffnet am Element");
        await core.ExecuteScriptAsync("document.body.click()");

        // Entfernen ohne Rueckfrage, dafuer Rueckgaengig
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.getElementById('btnRemove').click()");
        await Task.Delay(300);
        static string[] SavedIds(JsonNode? m) => m?["config"]?["widgets"]?.AsArray().Select(w => w!["id"]!.ToString()).ToArray() ?? [];
        var afterRemove = SavedIds(settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig"));
        Check(afterRemove.Length > 0 && !afterRemove.Contains("clock-1") && await Eval(core, "String(!document.querySelector('.undo').hidden)") == "true",
            "Einstellungen: Entfernen ohne Rückfrage, Leiste „Rückgängig“ erscheint", string.Join(",", afterRemove));
        await core.ExecuteScriptAsync("document.querySelector('.undo button').click()");
        await Task.Delay(300);
        var afterUndo = SavedIds(settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig"));
        Check(afterUndo.Contains("clock-1") && await Eval(core, "String(document.querySelector('.undo').hidden)") == "true",
            "Einstellungen: „Rückgängig“ holt das Widget zurück", string.Join(",", afterUndo));

        // Feste Angaben der Integrationen (IHostIntegration.AddSettingsInfo) kommen in den Einstellungen an
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=sp-1]')?.click()");
        await Task.Delay(300);
        var spHelp = await Eval(core, "document.getElementById('inspector').textContent");
        Check(spHelp.Contains("http://127.0.0.1:8888/test-callback"), "Einstellungen: Spotify-Redirect-URI kommt von der Integration",
            spHelp.Length > 200 ? spHelp[..200] : spHelp);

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

        // Eckenradius: allgemein unter „Allgemein“, je Kachel eigener Wert oder „Einheitlich“
        JsonNode? SavedClock() => settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["widgets"]?.AsArray()
            .First(w => w?["id"]?.ToString() == "clock-1");
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=clock-1]')?.click()");
        await Task.Delay(300);
        const string clockRadius = "(() => { const i = document.getElementById('tileRadius'); return i.value + '|' + i.closest('.row').querySelector('label').textContent; })()";
        Check(await Eval(core, clockRadius) == "0|EckenradiusEinheitlich (Allgemein)", "Widget: Eckenradius „Einheitlich“", await Eval(core, clockRadius));
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("""
            { const r = document.getElementById('tileRadius'); r.value = '4';
              r.dispatchEvent(new Event('input', { bubbles: true })); r.dispatchEvent(new Event('change', { bubbles: true })); }
            """);
        await Task.Delay(300);
        Check(SavedClock()?["radius"]?.ToString() == "4" && await Eval(core, clockRadius) == "4|EckenradiusEigener Wert"
            && await Eval(core, "document.querySelector('#preview [data-id=clock-1]').style.getPropertyValue('--pv-r') !== ''") == "true",
            "Widget: eigener Eckenradius (gespeichert, Vorschau)", await Eval(core, clockRadius));
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"general\"]').click()");
        Check((await Eval(core, "document.getElementById('general').textContent")).Contains("1 Kachel hat einen eigenen Eckenradius"), "Allgemein: Hinweis auf Kacheln mit eigenem Eckenradius");
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=layout]').click(); document.querySelector('#inspector [data-radius-reset]').click()");
        await Task.Delay(300);
        Check(SavedClock() is JsonObject c && !c.ContainsKey("radius") && await Eval(core, clockRadius) == "0|EckenradiusEinheitlich (Allgemein)",
            "Widget: „Einheitlich“ entfernt den eigenen Eckenradius", SavedClock()?.ToJsonString() ?? "");
        await HotkeyAsync(t);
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

        // Echter Mausklick auf ein Widget einer anderen Seite: Einstellungen und Edge springen auf dessen Seite
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=layout]').click(); document.querySelector('#pages [data-page=\"0\"]').click(); document.querySelector('#items [data-id=dc-1]').scrollIntoView()");
        await Task.Delay(200);
        settingsMessages.Clear();
        var pt = (await Eval(core, "(() => { const r = document.querySelector('#items [data-id=dc-1]').getBoundingClientRect(); return Math.round(r.left + 20) + ',' + Math.round(r.top + r.height / 2); })()")).Split(',');
        foreach (var ev in new[] { "mousePressed", "mouseReleased" })
            await core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $$"""{ "type": "{{ev}}", "x": {{pt[0]}}, "y": {{pt[1]}}, "button": "left", "clickCount": 1 }""");
        await Task.Delay(300);
        Check(settingsMessages.Any(m => m["type"]?.ToString() == "showPage" && m["index"]?.ToString() == "2")
              && await Eval(core, "document.querySelector('#pages .page-tab.on')?.dataset.page + '|' + document.querySelector('#items .item.selected')?.dataset.id") == "2|dc-1",
            "Einstellungen: Mausklick auf ein Widget springt auf seine Seite", string.Join(",", settingsMessages.Select(m => m["type"] + "" + m["index"])));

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

        // Neue Seite: der Edge bekommt erst die Konfiguration mit der neuen Seite, dann den Sprung dorthin
        // (sonst begrenzt er auf die alte Seitenzahl und zeigt die vorletzte Seite)
        settingsMessages.Clear();
        var before = int.Parse(await Eval(core, "String(document.querySelectorAll('#pages [data-page]').length)"));
        await core.ExecuteScriptAsync("document.querySelector('#pages [data-add]').click()");
        await Task.Delay(400);
        var order = string.Join(",", settingsMessages.Select(m => m["type"]?.ToString()).Where(x => x is "saveConfig" or "showPage"));
        var savedPages = settingsMessages.FirstOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["pages"]?.ToString();
        var shown = settingsMessages.FirstOrDefault(m => m["type"]?.ToString() == "showPage")?["index"]?.ToString();
        Check(order.StartsWith("saveConfig,showPage") && savedPages == (before + 1).ToString() && shown == before.ToString(),
            "Neue Seite: Konfiguration vor dem Sprung, Sprung auf die neue Seite", $"{order} pages={savedPages} index={shown}");

        await UpdatesAsync(t);
        await ContextMenuAsync(t);
        await WidgetHotkeyAsync(t);
    }

    /// <summary>Rechtsklick auf ein Element: kompaktes Menue, Seiten und Stapelziele im Untermenue.</summary>
    private static async Task ContextMenuAsync(TestHost t)
    {
        var core = t.Core;
        await core.ExecuteScriptAsync("""
            document.querySelector('#tabs [data-view=layout]').click();
            const el = document.querySelector('#items [data-id=clock-1]'), r = el.getBoundingClientRect();
            el.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true, clientX: r.x + 10, clientY: r.y + 5 }));
            """);
        await Task.Delay(200);
        const string menu = """
            (() => { const m = document.querySelector('.menu.ctx'), r = m.getBoundingClientRect();
              return [getComputedStyle(m).display, Math.round(r.width) < 320 && r.right <= innerWidth && r.bottom <= innerHeight,
                m.querySelectorAll(':scope > button[data-act=page]').length, m.querySelectorAll('.sub-menu button[data-act=page]').length > 0,
                m.querySelectorAll(':scope > hr').length > 0].join('|'); })()
            """;
        Check(await Eval(core, menu) == "block|true|0|true|true", "Kontextmenü: schmal, im Fenster, Seiten im Untermenü", await Eval(core, menu));
        await core.ExecuteScriptAsync("[...document.querySelectorAll('.menu.ctx .sub-open')].find(b => b.textContent.includes('Seite')).click()");
        await Task.Delay(100);
        Check(await Eval(core, "getComputedStyle(document.querySelector('.menu.ctx .sub.open .sub-menu')).display") == "block",
            "Kontextmenü: Untermenü öffnet auch per Klick");
        await core.ExecuteScriptAsync("document.body.click()");
    }

    /// <summary>Karte „Updates“: Stand vom Host (UpdateService.Status), Suchen, Installieren, automatisch aus.</summary>
    private static async Task UpdatesAsync(TestHost t)
    {
        var core = t.Core;
        var settingsMessages = t.SettingsMessages;
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"general\"]').click()");
        const string card = "document.getElementById('cardUpdate').textContent";
        var text = await Eval(core, card);
        Check(text.Contains("Version 1.0.0") && text.Contains("Aktuell") && await Eval(core, "String(!document.getElementById('gUpdInstall'))") == "true",
            "Updates: Version und Stand, ohne neue Version kein Installieren-Knopf", text);

        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.getElementById('gUpdCheck').click()");
        await Task.Delay(200);
        Check(settingsMessages.Any(m => m["type"]?.ToString() == "updateCheck"), "Updates: „Jetzt suchen“ schickt updateCheck");

        core.PostWebMessageAsJson("""{ "type": "update", "update": { "active": true, "busy": true, "text": "Suche nach einer neuen Version…" } }""");
        await Task.Delay(200);
        Check(await Eval(core, "String(document.getElementById('gUpdCheck').disabled)") == "true", "Updates: während der Suche ist der Knopf aus");

        core.PostWebMessageAsJson("""{ "type": "update", "update": { "active": true, "busy": false, "text": "Version 2.0.0 ist verfügbar.", "latest": "2.0.0" } }""");
        await Task.Delay(200);
        Check((await Eval(core, "document.getElementById('status').textContent")).Contains("Version 2.0.0 verfügbar"), "Updates: Hinweis in der Statuszeile");
        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.getElementById('gUpdInstall').click()");
        await Task.Delay(200);
        Check(settingsMessages.Any(m => m["type"]?.ToString() == "updateInstall"), "Updates: Installieren schickt updateInstall");

        settingsMessages.Clear();
        await core.ExecuteScriptAsync("document.getElementById('gAutoUpd').click()");
        await Task.Delay(300);
        var auto = settingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["autoUpdate"]?.ToString();
        Check(auto == "false", "Updates: „Automatisch aktualisieren“ aus wird gespeichert", auto ?? "");

        core.PostWebMessageAsJson("""{ "type": "update", "update": { "active": false, "busy": false, "text": "Nur in veröffentlichten Versionen." } }""");
        await Task.Delay(200);
        Check(await Eval(core, "String(!document.getElementById('gUpdCheck') && !document.getElementById('gAutoUpd'))") == "true",
            "Updates: beim Entwickeln nur der Hinweis, keine Knöpfe");
    }

    /// <summary>Allgemein: Tastenkuerzel fuer die Maus-Sperre aufnehmen, belegt, abschalten.</summary>
    private static async Task HotkeyAsync(TestHost t)
    {
        var core = t.Core;
        const string button = "document.getElementById('gHotkey')";
        const string hint = "document.getElementById('gHotkeySub').textContent";
        Task Press(string key, int code, string mods) => core.ExecuteScriptAsync(
            $"{button}.dispatchEvent(new KeyboardEvent('keydown', {{ key: '{key}', keyCode: {code}, bubbles: true, cancelable: true, {mods} }}))");
        JsonNode? Saved() => t.SettingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"];

        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=\"general\"]').click()");
        Check(await Eval(core, button + ".textContent") == "Strg+Alt+D", "Tastenkürzel: Standard ist Strg+Alt+D");

        t.SettingsMessages.Clear();
        await core.ExecuteScriptAsync($"{button}.focus(); {button}.click()");
        await Press("c", 67, "ctrlKey: true");
        Check((await Eval(core, hint)).StartsWith("Mindestens zwei"), "Tastenkürzel: Strg+C wird abgelehnt", await Eval(core, hint));
        await Press("@", 81, "ctrlKey: true, altKey: true");
        Check((await Eval(core, hint)).Contains("„@“"), "Tastenkürzel: AltGr-Zeichen wird abgelehnt", await Eval(core, hint));
        await Press("Escape", 27, "ctrlKey: false");
        await Task.Delay(200);
        Check(await Eval(core, button + ".textContent") == "Strg+Alt+D" && Saved() == null, "Tastenkürzel: Esc bricht ab, ohne zu speichern");

        await core.ExecuteScriptAsync(button + ".click()");
        await Press("M", 77, "ctrlKey: true, shiftKey: true");
        await Task.Delay(200);
        Check(Saved()?["mouseHotkey"]?.ToString() == "Ctrl+Shift+M" && await Eval(core, button + ".textContent") == "Strg+Umschalt+M",
            "Tastenkürzel: neue Kombination wird gespeichert", Saved()?["mouseHotkey"]?.ToString() ?? "");

        core.PostWebMessageAsJson("""{ "type": "status", "mouseHotkeyTaken": true }""");
        await Task.Delay(200);
        Check((await Eval(core, hint)).Contains("belegt"), "Tastenkürzel: belegte Kombination wird gemeldet", await Eval(core, hint));
        core.PostWebMessageAsJson("""{ "type": "status", "mouseHotkeyTaken": false }""");
        await Task.Delay(200);

        await core.ExecuteScriptAsync("document.getElementById('gHotkeyOn').click()");
        await Task.Delay(200);
        Check(Saved()?["mouseHotkey"]?.ToString() == "" && await Eval(core, $"String(!{button})") == "true", "Tastenkürzel: abschalten");
        await core.ExecuteScriptAsync("document.getElementById('gHotkeyOn').click()");
        await Task.Delay(200);
        Check(Saved() is { } on && on["mouseHotkey"] == null && await Eval(core, button + ".textContent") == "Strg+Alt+D", "Tastenkürzel: wieder an mit dem Standard");
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=layout]').click()");
    }

    /// <summary>Eigenschafts-Typ hotkey (Fenster andocken: Kuerzel fuer die Leiste): aufnehmen, belegt melden, entfernen.</summary>
    private static async Task WidgetHotkeyAsync(TestHost t)
    {
        var core = t.Core;
        var cfg = t.Config.DeepClone();
        cfg["widgets"]!.AsArray().Add(new JsonObject { ["id"] = "win-1", ["type"] = "window", ["x"] = 0, ["y"] = 0, ["w"] = 640, ["h"] = 720, ["settings"] = new JsonObject() });
        core.PostWebMessageAsJson(SettingsState(cfg, t.Manifests).ToJsonString());
        await Task.Delay(300);
        await core.ExecuteScriptAsync("document.querySelector('#tabs [data-view=layout]').click(); document.querySelector('#items [data-id=\"win-1\"]')?.click()");
        await Task.Delay(300);
        const string row = "(() => { const b = document.querySelector('#inspector [data-hotkey=barHotkey]'); return b ? b.textContent + '|' + b.closest('.row').querySelector('.sub').textContent : 'fehlt'; })()";
        Check(await Eval(core, row) == "Keins|Blendet die Leiste ein und aus, auch mitten im Spiel", "Fenster andocken: Tastenkürzel für die Leiste, noch keins", await Eval(core, row));

        JsonNode? Saved() => t.SettingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"]?["widgets"]?.AsArray()
            .FirstOrDefault(w => w?["id"]?.ToString() == "win-1")?["settings"];
        t.SettingsMessages.Clear();
        await core.ExecuteScriptAsync("""
            { const b = document.querySelector('#inspector [data-hotkey=barHotkey]'); b.focus(); b.click();
              b.dispatchEvent(new KeyboardEvent('keydown', { key: 'c', keyCode: 67, ctrlKey: true, bubbles: true, cancelable: true })); }
            """);
        Check((await Eval(core, row)).Contains("Mindestens zwei"), "Fenster andocken: Kürzel nach den Regeln des Hosts", await Eval(core, row));
        await core.ExecuteScriptAsync("document.querySelector('#inspector [data-hotkey=barHotkey]').dispatchEvent(new KeyboardEvent('keydown', { key: 'b', keyCode: 66, ctrlKey: true, altKey: true, bubbles: true, cancelable: true }))");
        await Task.Delay(300);
        Check(Saved()?["barHotkey"]?.ToString() == "Ctrl+Alt+B" && (await Eval(core, row)).StartsWith("Strg+Alt+B|")
            && await Eval(core, "document.activeElement?.dataset.hotkey ?? ''") == "barHotkey",
            "Fenster andocken: Kürzel aufgenommen und gespeichert", Saved()?.ToJsonString() ?? "");

        core.PostWebMessageAsJson("""{ "type": "native", "native": { "win-1": { "window": { "docked": null, "hotkeysTaken": ["barHotkey"] } } } }""");
        await Task.Delay(300);
        Check((await Eval(core, row)).Contains("belegt"), "Fenster andocken: belegtes Kürzel wird gemeldet", await Eval(core, row));

        await core.ExecuteScriptAsync("document.querySelector('#inspector [data-hotkey-clear=barHotkey]').click()");
        await Task.Delay(300);
        Check(Saved() is JsonObject s && !s.ContainsKey("barHotkey") && (await Eval(core, row)).StartsWith("Keins|"), "Fenster andocken: Kürzel entfernen", Saved()?.ToJsonString() ?? "");
    }
}
