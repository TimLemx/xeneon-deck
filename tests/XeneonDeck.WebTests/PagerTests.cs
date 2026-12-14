using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>
/// Blaettern mit dem Finger mitten auf der Kachel, auch ueber einer Liste mit eigenem Scrollbereich (kleiner Kalender):
/// kurze Liste blaettert sofort, lange Liste scrollt erst und blaettert am Ende. Laedt die Shell dafuer neu.
/// </summary>
internal static class PagerTests
{
    private const string Pager = "document.getElementById('pager')";
    private const string List = "document.getElementById('list')";
    private const string Page = "String(Math.round(" + Pager + ".scrollTop / " + Pager + ".clientHeight))";

    public static async Task RunAsync(TestHost t)
    {
        var core = t.Core;
        t.Frames.Clear();
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(2500);
        core.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = "config",
            ["config"] = JsonNode.Parse("""{ "gap": 0, "pages": 1, "widgets": [ { "id": "cal-1", "type": "calendar", "x": 0, "y": 0, "w": 480, "h": 360, "settings": {} } ] }"""),
            ["manifests"] = t.Manifests.DeepClone(),
            ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
        }.ToJsonString());
        await Task.Delay(1500);
        await t.FindFramesAsync();
        if (t.Frame("calendar") is not { } cal) { Check(false, "Blättern: Kalender gefunden"); return; }

        await SendEvents(core, 1);
        Check(await Eval(cal, "String(document.querySelectorAll('.deck-dots.on > i').length)") == "2"
            && await Eval(cal, $"String({List}.scrollHeight <= {List}.clientHeight)") == "true", "Blättern: kleiner Kalender hat zwei Seiten, kurze Liste passt");
        await Swipe(core, 260, 100);
        Check(await Eval(cal, Page) == "1", "Blättern: Wischen über der kurzen Terminliste zeigt den Monat", await Eval(cal, Page));
        await Swipe(core, 100, 260);
        Check(await Eval(cal, Page) == "0", "Blättern: Wischen über dem Monat geht zurück zur Liste", await Eval(cal, Page));

        await SendEvents(core, 8);
        await Swipe(core, 260, 100);
        Check(await Eval(cal, $"String({List}.scrollTop > 20)") == "true" && await Eval(cal, Page) == "0", "Blättern: lange Terminliste scrollt zuerst", await Eval(cal, Page));
        await cal.ExecuteScriptAsync($"{List}.scrollTo({{ top: 99999, behavior: 'instant' }})");
        await Task.Delay(200);
        await Swipe(core, 260, 100);
        Check(await Eval(cal, Page) == "1", "Blättern: am Ende der langen Terminliste zeigt Wischen den Monat", await Eval(cal, Page));
    }

    /// <summary>Ganztaegige Termine von heute, damit die Uhrzeit des Testlaufs keine Rolle spielt.</summary>
    private static async Task SendEvents(CoreWebView2 core, int count)
    {
        var events = new JsonArray();
        for (var i = 0; i < count; i++)
            events.Add(new JsonObject
            {
                ["cal"] = "a", ["title"] = "Termin " + i, ["allDay"] = true,
                ["start"] = DateTime.Today.ToString("yyyy-MM-dd"), ["end"] = DateTime.Today.AddDays(1).ToString("yyyy-MM-dd"),
            });
        core.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = "native",
            ["native"] = new JsonObject
            {
                ["cal-1"] = new JsonObject
                {
                    ["calendar"] = new JsonObject
                    {
                        ["accounts"] = 1, ["updated"] = DateTime.Now.ToString("s"), ["errors"] = new JsonArray(), ["events"] = events,
                        ["calendars"] = new JsonArray(new JsonObject { ["id"] = "a", ["name"] = "Privat", ["color"] = "#1badf8" }),
                    },
                },
            },
        }.ToJsonString());
        await Task.Delay(500);
    }

    /// <summary>Ein echter Finger senkrecht durch die Mitte der Kachel.</summary>
    private static async Task Swipe(CoreWebView2 core, int from, int to)
    {
        Task Touch(string type, int? y) => core.CallDevToolsProtocolMethodAsync("Input.dispatchTouchEvent", new JsonObject
        {
            ["type"] = type,
            ["touchPoints"] = y == null ? new JsonArray() : new JsonArray(new JsonObject { ["x"] = 200, ["y"] = y, ["id"] = 1 }),
        }.ToJsonString());
        await Touch("touchStart", from);
        var step = Math.Sign(to - from) * 20;
        for (var y = from + step; y != to + step; y += step) await Touch("touchMove", y);
        await Touch("touchEnd", null);
        await Task.Delay(1200);
    }
}
