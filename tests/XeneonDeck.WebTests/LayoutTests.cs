using System.Text.Json.Nodes;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>
/// Einstellungen, Reiter „Layout“: freier Platz fuer neue Widgets, Verlauf (Strg+Z/Strg+Y), Bedienung nur mit der
/// Tastatur (Liste, Vorschau, Kontextmenue) und Beschriftungen. Laedt die Seite dafuer neu. Seite 1 ist voll belegt.
/// </summary>
internal static class LayoutTests
{
    private const string Selected = "(document.querySelector('#items .item.selected')?.dataset.id ?? '-')";
    private const string Bar = "document.querySelector('.undo').hidden ? '' : document.querySelector('.undo span').textContent";

    public static async Task RunAsync(TestHost t)
    {
        await Navigate(t.Core, Deck + "/settings/index.html");
        await Task.Delay(1200);
        await FreeSpotAsync(t);
        await KeyboardAsync(t);
        await MenuAsync(t);
        await HistoryAsync(t);
        await LabelsAsync(t);
    }

    private static async Task<JsonNode?> Saved(TestHost t)
    {
        await Task.Delay(300);
        return t.SettingsMessages.LastOrDefault(m => m["type"]?.ToString() == "saveConfig")?["config"];
    }

    private static JsonObject? Widget(JsonNode? config, string id) =>
        config?["widgets"]?.AsArray().FirstOrDefault(w => w?["id"]?.ToString() == id)?.AsObject();

    private static string Geo(JsonObject? w) => w == null ? "-" : $"{w["page"] ?? 0}:{w["x"]},{w["y"]},{w["w"]},{w["h"]}";

    /// <summary>Taste auf dem Element mit dem Fokus (oder auf dem Dokument).</summary>
    private static Task Key(TestHost t, string key, string mods = "") => t.Core.ExecuteScriptAsync(
        $"(document.activeElement || document.body).dispatchEvent(new KeyboardEvent('keydown', {{ key: '{key}', bubbles: true, cancelable: true{mods} }}))");

    private const string Ctrl = ", ctrlKey: true";

    private static async Task FreeSpotAsync(TestHost t)
    {
        var core = t.Core;
        t.SettingsMessages.Clear();
        await core.ExecuteScriptAsync("document.getElementById('btnAdd').click(); document.querySelector('#addList [data-type=clock]').click()");
        var config = await Saved(t);
        var added = config?["widgets"]?.AsArray().LastOrDefault()?.AsObject();
        // Seite 1 und 2 sind voll, auf Seite 3 liegt Discord links (960 breit)
        Check(added?["type"]?.ToString() == "clock" && added["page"]?.ToString() == "2" && (int)added["x"]! >= 960,
            "Neues Widget: kein Platz auf der Seite, also auf die nächste mit freier Fläche", Geo(added));
        var order = string.Join(",", t.SettingsMessages.Select(m => m["type"]?.ToString()).Where(x => x is "saveConfig" or "showPage"));
        Check(order.StartsWith("saveConfig,showPage"), "Neues Widget: Konfiguration vor dem Sprung auf seine Seite", order);
        Check((await Eval(core, Bar)).Contains("Kein Platz auf Seite 1"), "Neues Widget: Hinweis, wo es liegt", await Eval(core, Bar));
        await core.ExecuteScriptAsync("document.querySelector('.undo button').click()");
        Check((await Saved(t))?["widgets"]?.AsArray().Count == t.Config["widgets"]!.AsArray().Count, "Neues Widget: „Rückgängig“ nimmt es wieder weg");

        // Keine volle Flaeche, aber mehr als die Mindestgroesse: kleiner einpassen
        await core.ExecuteScriptAsync("""
            document.querySelector('#pages [data-page="0"]').click();
            document.querySelector('#items [data-id=yt-1]').click();
            const h = document.querySelector('#inspector [data-geo=h]'); h.value = 360; h.dispatchEvent(new Event('change', { bubbles: true }));
            document.getElementById('btnAdd').click(); document.querySelector('#addList [data-type=clock]').click();
            """);
        added = (await Saved(t))?["widgets"]?.AsArray().LastOrDefault()?.AsObject();
        Check(Geo(added) == "0:0,360,640,360", "Neues Widget: passt sich in die Lücke ein", Geo(added));
        await Key(t, "z", Ctrl);
        await Key(t, "z", Ctrl);
        Check(Geo(Widget(await Saved(t), "yt-1")) == "0:0,0,640,720", "Verlauf: zwei Schritte zurück zum Anfang", Geo(Widget(await Saved(t), "yt-1")));

        // Auf eine volle Seite verschieben: geht, aber mit Hinweis; aus einem Stapel loesen findet einen freien Platz
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=dc-1]').click()");
        await MenuAct(t, "dc-1", "[data-act=page][data-page=\"0\"]");
        Check(Geo(Widget(await Saved(t), "dc-1")).StartsWith("0:") && (await Eval(core, Bar)).Contains("überdeckt"), "Auf volle Seite verschieben: Hinweis auf die Überdeckung", await Eval(core, Bar));
        await Key(t, "z", Ctrl);
        await MenuAct(t, "eigen-1", "[data-act=stack][data-target=clock-1]");
        Check(Widget(await Saved(t), "eigen-1")?["stack"]?.ToString() == "clock-1", "Stapeln über das Kontextmenü");
        await MenuAct(t, "eigen-1", "[data-act=page][data-page=\"2\"]");
        var moved = Widget(await Saved(t), "eigen-1");
        Check(moved?["stack"] == null && moved?["page"]?.ToString() == "2" && (int)moved["x"]! >= 960, "Widget im Stapel verschieben: verlässt ihn und bekommt freien Platz", Geo(moved));
        await Key(t, "z", Ctrl);
        await Key(t, "z", Ctrl);
        Check(Geo(Widget(await Saved(t), "eigen-1")) == "0:1920,0,640,720", "Verlauf: Stapeln und Verschieben zurückgenommen", Geo(Widget(await Saved(t), "eigen-1")));
    }

    private static Task MenuAct(TestHost t, string id, string action) => t.Core.ExecuteScriptAsync(
        $"document.querySelector('#items [data-id={id}]').dispatchEvent(new MouseEvent('contextmenu', {{ bubbles: true, cancelable: true }})); document.querySelector('.menu.ctx {action.Replace("'", "\\'")}').click()");

    private static async Task KeyboardAsync(TestHost t)
    {
        var core = t.Core;
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=yt-1]').click(); document.activeElement.blur()");
        Check(await Eval(core, "document.querySelectorAll('#items [tabindex=\"0\"]').length + '|' + document.querySelectorAll('#preview [tabindex=\"0\"]').length") == "1|1",
            "Tastatur: Liste und Vorschau haben je einen Tab-Stopp");

        // Pfeile und Entf wirken nur, wenn eine Kachel oder ein Listeneintrag den Fokus hat
        t.SettingsMessages.Clear();
        await Key(t, "ArrowDown");
        await Key(t, "Delete");
        await core.ExecuteScriptAsync("document.getElementById('btnReload').focus()");
        await Key(t, "ArrowRight");
        await Key(t, "Delete");
        Check(await Saved(t) == null, "Tastatur: Pfeile und Entf ändern nichts, wenn kein Element den Fokus hat");

        await core.ExecuteScriptAsync("document.querySelector('#items [tabindex=\"0\"]').focus()");
        await Key(t, "ArrowDown");
        Check(await Eval(core, Selected + " + '|' + document.activeElement.dataset.id") == "clock-1|clock-1", "Tastatur: Pfeil in der Liste wählt das nächste Widget", await Eval(core, Selected));
        Check(await Saved(t) == null, "Tastatur: Pfeile in der Liste verschieben nichts");
        await Key(t, "Enter");
        Check(await Eval(core, "String(document.getElementById('inspector').contains(document.activeElement))") == "true", "Tastatur: Eingabe springt in die Eigenschaften");

        await core.ExecuteScriptAsync("document.querySelector('#preview [tabindex=\"0\"]').focus()");
        await Key(t, "ArrowLeft");
        Check(Geo(Widget(await Saved(t), "clock-1")) == "0:560,0,640,720", "Tastatur: Pfeil auf der Kachel verschiebt sie um ein Feld", Geo(Widget(await Saved(t), "clock-1")));
        await Key(t, "z", Ctrl);

        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=clock-1]').focus()");
        await Key(t, "Delete");
        Check(Widget(await Saved(t), "clock-1") == null && await Eval(core, "document.activeElement.dataset.id ?? ''") == "sp-1", "Tastatur: nach Entf hat das nächste Widget den Fokus",
            await Eval(core, "document.activeElement.outerHTML.slice(0, 120)"));
        await Key(t, "z", Ctrl);
        Check(Widget(await Saved(t), "clock-1") != null && await Eval(core, Selected) == "clock-1", "Verlauf: Entferntes ist zurück und gewählt", await Eval(core, Selected));
    }

    private static async Task MenuAsync(TestHost t)
    {
        var core = t.Core;
        const string focused = "document.activeElement.textContent.trim()";
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=clock-1]').focus(); document.activeElement.dispatchEvent(new MouseEvent('contextmenu', { bubbles: true, cancelable: true }))");
        Check(await Eval(core, focused) == "Duplizieren" && await Eval(core, "document.activeElement.getAttribute('role') + '|' + document.querySelector('.menu.ctx').getAttribute('role')") == "menuitem|menu",
            "Kontextmenü: der erste Eintrag hat den Fokus", await Eval(core, focused));
        await Key(t, "ArrowDown");
        await Key(t, "ArrowRight");
        Check(await Eval(core, "String(!!document.activeElement.closest('.sub-menu')) + '|' + document.querySelector('.sub.open > button').getAttribute('aria-expanded')") == "true|true",
            "Kontextmenü: Pfeil nach rechts öffnet das Untermenü", await Eval(core, focused));
        await Key(t, "Escape");
        Check(await Eval(core, focused) == "Stapeln auf" && await Eval(core, "document.querySelector('.menu.ctx').style.display") == "block", "Kontextmenü: Escape schließt zuerst das Untermenü", await Eval(core, focused));
        await Key(t, "ArrowUp");
        await Key(t, "ArrowUp");
        Check(await Eval(core, focused) == "Entfernen", "Kontextmenü: Pfeile laufen am Ende weiter", await Eval(core, focused));
        await Key(t, "Escape");
        Check(await Eval(core, "document.querySelector('.menu.ctx').style.display + '|' + document.activeElement.dataset.id") == "none|clock-1", "Kontextmenü: Escape gibt den Fokus zurück");
    }

    private static async Task HistoryAsync(TestHost t)
    {
        var core = t.Core;
        async Task<string> Clock() => Geo(Widget(await Saved(t), "clock-1"));
        t.SettingsMessages.Clear();
        await core.ExecuteScriptAsync("document.querySelector('#preview [tabindex=\"0\"]').focus()");
        for (var i = 0; i < 3; i++) await Key(t, "ArrowLeft");
        Check(await Clock() == "0:400,0,640,720", "Verlauf: Ausgangslage, drei Felder verschoben", await Clock());
        await core.ExecuteScriptAsync("document.getElementById('prop-showSeconds')?.click()");
        Check(Widget(await Saved(t), "clock-1")?["settings"]?["showSeconds"] != null, "Verlauf: Eigenschaft geändert", (await Saved(t))?.ToJsonString() ?? "");
        await Key(t, "z", Ctrl);
        var back = Widget(await Saved(t), "clock-1");
        Check(back?["settings"]?["showSeconds"] == null && Geo(back) == "0:400,0,640,720", "Verlauf: Strg+Z nimmt nur die Eigenschaft zurück", back?.ToJsonString() ?? "");
        await Key(t, "z", Ctrl);
        Check(await Clock() == "0:640,0,640,720", "Verlauf: dicht aufeinander folgende Pfeiltasten sind ein Schritt", await Clock());
        await Key(t, "y", Ctrl);
        Check(await Clock() == "0:400,0,640,720", "Verlauf: Strg+Y stellt wieder her", await Clock());
        await Key(t, "z", Ctrl);

        // Im Textfeld gehoert Strg+Z dem Textfeld
        await Task.Delay(300);
        var before = t.SettingsMessages.Count(m => m["type"]?.ToString() == "saveConfig");
        await core.ExecuteScriptAsync("document.querySelector('#inspector [data-geo=x]').focus()");
        await Key(t, "y", Ctrl);
        await Task.Delay(300);
        Check(t.SettingsMessages.Count(m => m["type"]?.ToString() == "saveConfig") == before, "Verlauf: Strg+Y im Zahlenfeld gehört dem Feld");

        // Farben und Schalter: jeder Schritt zurueck nimmt genau eine Eigenschaft zurueck, die anderen bleiben
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=dc-1]').click()");
        async Task Prop(string key, string change)
        {
            await core.ExecuteScriptAsync($"(() => {{ const i = document.querySelector('#inspector [data-prop={key}]'); i.focus(); {change} i.dispatchEvent(new Event('change', {{ bubbles: true }})); }})()");
            await Task.Delay(150);
        }
        const string drag = "for (const c of ['#111111', '#222222', '#0b1526']) { i.value = c; i.dispatchEvent(new Event('input', { bubbles: true })); }";
        async Task<string> Dc() => Widget(await Saved(t), "dc-1")?["settings"]?.ToJsonString() ?? "-";
        await Prop("showNames", "i.checked = false;");
        await Task.Delay(1100);   // sonst zaehlen beide Klicks als ein Schritt
        await Prop("showNames", "i.checked = true;");
        await Prop("textColor", drag);
        await Prop("accentColor", drag);
        var trail = await Dc();
        for (var i = 0; i < 4; i++) { await Key(t, "z", Ctrl); trail += " " + await Dc(); }
        Check(trail == """{"showNames":true,"textColor":"#0b1526","accentColor":"#0b1526"} {"showNames":true,"textColor":"#0b1526"} {"showNames":true} {"showNames":false} {}""",
            "Verlauf: Farbe ziehen ist ein Schritt, Strg+Z nimmt je eine Eigenschaft zurück", trail);

        // Aendert der Host selbst etwas, darf der Verlauf das nicht ueberschreiben
        await core.ExecuteScriptAsync("document.querySelector('#preview [tabindex=\"0\"]').focus()");
        await Key(t, "ArrowLeft");
        var fromHost = (await Saved(t))!.DeepClone();
        Widget(fromHost, "sp-1")!["settings"] = new JsonObject { ["spotifyCode"] = "neu" };
        core.PostWebMessageAsJson(SettingsState(fromHost, t.Manifests).ToJsonString());
        await Task.Delay(400);
        t.SettingsMessages.Clear();
        await Key(t, "z", Ctrl);
        Check(await Saved(t) == null, "Verlauf: nach einer Änderung des Hosts leer");
    }

    private static async Task LabelsAsync(TestHost t)
    {
        var core = t.Core;
        t.SettingsMessages.Clear();
        await core.ExecuteScriptAsync("document.querySelector('#items [data-id=clock-1]').click(); document.querySelector('label[for=prop-showSeconds]').click()");
        Check(Widget(await Saved(t), "clock-1")?["settings"]?["showSeconds"]?.ToString() == "false", "Beschriftungen: Klick auf „Sekunden anzeigen“ schaltet um");
        // Jedes sichtbare Feld hat einen Namen, jede Beschriftung ein Feld
        const string unnamed = """
            [...document.querySelectorAll('#inspector input, #inspector select, #general input, #general select')]
              .filter(f => !f.labels.length && !f.getAttribute('aria-label')).map(f => f.id || f.outerHTML.slice(0, 60))
              .concat([...document.querySelectorAll('#inspector label, #general label')].filter(l => !l.control).map(l => 'Label ' + l.textContent.slice(0, 40)))
            """;
        var bad = await Eval(core, $$"""
            (() => { const out = [];
              for (const id of [...document.querySelectorAll('#items .item')].map(e => e.dataset.id)) {
                document.querySelector('#items [data-id="' + id + '"]').click();
                out.push(...{{unnamed}});
              }
              return [...new Set(out)].join(', '); })()
            """);
        Check(bad == "", "Beschriftungen: jedes Feld hat einen Namen", bad);
    }
}
