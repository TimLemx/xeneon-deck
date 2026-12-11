using System.Text.Json.Nodes;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>
/// Zu 1) Seitenuebersicht der Shell: Zusammenziehen (vom Host gemeldet) zeigt alle Seiten verkleinert, Antippen waehlt eine;
/// ein zweiter Finger in einem Widget ist keine Wischgeste. Endet wieder auf Seite 1 ohne Uebersicht.
/// </summary>
internal static class OverviewTests
{
    // Aktuelle Seite laut Seitenpunkten der Shell
    private const string Page = "String([...document.querySelectorAll('#dots i')].findIndex(i => i.classList.contains('on')))";
    private const string Open = "String(document.body.classList.contains('overview'))";

    public static async Task RunAsync(TestHost t)
    {
        var core = t.Core;
        Task<string> E(string js) => Eval(core, js);
        void Host(string json) => core.PostWebMessageAsJson(json);
        JsonObject? Last(string type) => t.ShellMessages.LastOrDefault(m => m["type"]?.ToString() == type);

        // Wischen im Widget: mit einem Finger Seitenwechsel, kommt ein zweiter Finger dazu, nicht
        if (t.Frame("clock") is { } clock)
        {
            const string touch = """
                const o = (type, x, id, primary) => document.body.dispatchEvent(new PointerEvent(type,
                  { bubbles: true, clientX: x, clientY: 300, pointerId: id, isPrimary: primary, pointerType: 'touch' }));
                """;
            await clock.ExecuteScriptAsync("(() => { " + touch + " o('pointerdown', 500, 1, true); o('pointerdown', 300, 2, false); o('pointerup', 100, 1, true); })()");
            await Task.Delay(300);
            Check(await E(Page) == "0", "Übersicht: zwei Finger im Widget wechseln nicht die Seite", await E(Page));
            await clock.ExecuteScriptAsync("(() => { " + touch + " o('pointerdown', 500, 1, true); o('pointerup', 100, 1, true); })()");
            await Task.Delay(300);
            Check(await E(Page) == "1", "Übersicht: ein Finger im Widget wechselt die Seite (Gegenprobe)", await E(Page));
            Host("""{ "type": "showPage", "index": 0 }""");
            await Task.Delay(600);
        }
        else Check(false, "Übersicht: Uhr-Widget gefunden");

        // Zusammenziehen: Uebersicht mit einer Karte je Seite, die aktuelle markiert
        t.ShellMessages.Clear();
        Host("""{ "type": "pinch", "dir": -1 }""");
        await Task.Delay(700);
        Check(await E(Open) == "true", "Übersicht: Zusammenziehen öffnet sie");
        Check(await E("String(document.querySelectorAll('#overview .ov-page').length)") == "3", "Übersicht: eine Karte je Seite");
        Check(await E("String([...document.querySelectorAll('.ov-page')].findIndex(b => b.classList.contains('on')))") == "0", "Übersicht: aktuelle Seite markiert");
        var page = Last("page");
        Check(page?["overview"]?.GetValue<bool>() == true, "Übersicht: Host erfährt davon (angedockte Fenster parken)", page?.ToJsonString() ?? "keine page-Nachricht");
        Check(t.ShellMessages.Where(m => m["type"]?.ToString() == "browser").All(m => m["visible"]?.GetValue<bool>() == false),
            "Übersicht: Browserfenster ausgeblendet");
        Check(Last("swipeZones")?["zones"]?.AsArray().Count == 0 && Last("tapZones")?["zones"]?.AsArray().Count == 0,
            "Übersicht: Wisch- und Tippbereiche abgemeldet", Last("tapZones")?.ToJsonString() ?? "keine Bereiche gemeldet");

        // Kacheln liegen verkleinert in der Karte ihrer Seite
        const string inCard = """
            (() => {
              const s = document.querySelector('iframe[src*="/widgets/sysmon/"]').closest('.slot').getBoundingClientRect();
              const c = document.querySelectorAll('.ov-page')[1].getBoundingClientRect();
              return String(s.left >= c.left - 1 && s.right <= c.right + 1 && s.top >= c.top - 1 && s.bottom <= c.bottom + 1 && s.width < c.width);
            })()
            """;
        const string rects = """
            JSON.stringify([document.querySelector('iframe[src*="/widgets/sysmon/"]').closest('.slot').getBoundingClientRect(),
              document.querySelectorAll('.ov-page')[1].getBoundingClientRect(), document.getElementById('stage').style.transform])
            """;
        Check(await E(inCard) == "true", "Übersicht: Kacheln von Seite 2 verkleinert in Karte 2", await E(rects));

        // Neue Host-Daten und Wischen aendern nichts, solange sie offen ist
        Host("""{ "type": "native", "native": {} }""");
        Host("""{ "type": "swipe", "dir": 1 }""");
        await Task.Delay(500);
        Check(await E(Open) == "true" && await E(inCard) == "true", "Übersicht: bleibt bei neuen Daten und Wischen");

        // Karte antippen: springt auf die Seite, Uebersicht zu
        await core.ExecuteScriptAsync("document.querySelectorAll('.ov-page')[1].click()");
        await Task.Delay(600);
        page = Last("page");
        Check(await E(Open) == "false" && await E(Page) == "1" && page?["index"]?.GetValue<int>() == 1 && page["overview"] == null,
            "Übersicht: Karte antippen wechselt auf diese Seite", page?.ToJsonString() ?? "");
        Check(await E("String([...document.querySelectorAll('.slot')].every(s => !s.style.transform))") == "true", "Übersicht: Kacheln wieder in voller Größe");

        // Auseinanderziehen schliesst, die Seite bleibt
        Host("""{ "type": "pinch", "dir": -1 }""");
        await Task.Delay(500);
        Host("""{ "type": "pinch", "dir": 1 }""");
        await Task.Delay(500);
        page = Last("page");
        Check(await E(Open) == "false" && await E(Page) == "1" && page?["overview"] == null, "Übersicht: Auseinanderziehen schließt sie", page?.ToJsonString() ?? "");

        // Daneben tippen schliesst ebenfalls
        Host("""{ "type": "pinch", "dir": -1 }""");
        await Task.Delay(500);
        await core.ExecuteScriptAsync("document.getElementById('overview').click()");
        await Task.Delay(500);
        Check(await E(Open) == "false" && await E(Page) == "1", "Übersicht: daneben tippen schließt sie");

        // Seite aus den Einstellungen gewaehlt: schliesst und springt
        Host("""{ "type": "pinch", "dir": -1 }""");
        await Task.Delay(500);
        Host("""{ "type": "showPage", "index": 0 }""");
        await Task.Delay(600);
        Check(await E(Open) == "false" && await E(Page) == "0", "Übersicht: Seite aus den Einstellungen schließt sie");

        // Mit nur einer Seite gibt es nichts zu waehlen
        var one = t.Config.DeepClone();
        one["pages"] = 1;
        Host(new JsonObject
        {
            ["type"] = "config", ["config"] = one, ["manifests"] = t.Manifests.DeepClone(),
            ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
        }.ToJsonString());
        Host("""{ "type": "pinch", "dir": -1 }""");
        await Task.Delay(400);
        Check(await E(Open) == "false", "Übersicht: bei nur einer Seite keine");
        Host(new JsonObject
        {
            ["type"] = "config", ["config"] = t.Config.DeepClone(), ["manifests"] = t.Manifests.DeepClone(),
            ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
        }.ToJsonString());
        await Task.Delay(600);
    }
}
