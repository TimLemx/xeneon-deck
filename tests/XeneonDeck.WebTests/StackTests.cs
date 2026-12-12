using System.Text.Json.Nodes;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>
/// Stapel: Wischen mit zwei Fingern (vom Host gemeldet) wechselt sofort das Widget, auch wenn es noch eigene Seiten hat,
/// und das Widget steht danach wieder dort, wo es vor der Geste stand. Laedt die Shell dafuer neu.
/// </summary>
internal static class StackTests
{
    private const string Dots = "String([...document.querySelectorAll('.sdots i')].findIndex(i => i.classList.contains('on')))";
    private const string Top = "String(Math.round(document.getElementById('pager').scrollTop))";

    public static async Task RunAsync(TestHost t)
    {
        var core = t.Core;
        void Vswipe(int dir, bool skipPages) => core.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = "vswipe", ["dir"] = dir, ["x"] = 900, ["y"] = 300, ["skipPages"] = skipPages,
        }.ToJsonString());

        t.Frames.Clear();
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(2500);
        var config = t.Config.DeepClone();
        var widgets = config["widgets"]!.AsArray();
        foreach (var w in widgets.Where(w => w!["id"]!.ToString() is not ("clock-1" or "eigen-1")).ToList()) widgets.Remove(w);
        widgets.First(w => w!["id"]!.ToString() == "eigen-1")!["stack"] = "clock-1";
        core.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = "config", ["config"] = config, ["manifests"] = t.Manifests.DeepClone(),
            ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
        }.ToJsonString());
        await Task.Delay(1500);
        await t.FindFramesAsync();
        if (t.Frame("clock") is not { } clock) { Check(false, "Stapel: Uhr-Widget gefunden"); return; }
        var height = int.Parse(await Eval(clock, "String(document.getElementById('pager').clientHeight)"));
        Check(await Eval(core, Dots) == "0" && await Eval(clock, "String(document.getElementById('pager').scrollHeight > document.getElementById('pager').clientHeight)") == "true",
            "Stapel: Uhr liegt vorn und hat eigene Seiten");

        // Echte Finger nach oben, der zweite setzt wie in der Praxis etwas spaeter auf: bis dahin scrollt der Browser
        // die Uhr schon mit. Waehrend der Bewegung meldet der Host die Geste.
        await Touch(core, "touchStart", 560, fingers: 1);
        for (var y = 540; y >= 440; y -= 20) await Touch(core, "touchMove", y, fingers: 1);
        await Touch(core, "touchStart", 440);
        for (var y = 420; y >= 340; y -= 20) await Touch(core, "touchMove", y);
        await Task.Delay(100);
        var during = int.Parse(await Eval(clock, Top));
        Check(during > 20, "Stapel: Gegenprobe, die Finger scrollen die Uhr mit", during.ToString());
        Vswipe(1, skipPages: true);
        for (var y = 320; y >= 200; y -= 20) await Touch(core, "touchMove", y);
        await Touch(core, "touchEnd", null);
        await Task.Delay(1500);
        Check(await Eval(core, Dots) == "1", "Stapel: zwei Finger wechseln das Widget schon auf der ersten Seite", await Eval(core, Dots));
        Check(await Eval(clock, Top) == "0", "Stapel: die Uhr steht danach wieder auf der ersten Seite", await Eval(clock, Top));

        Vswipe(-1, skipPages: true);
        await Task.Delay(600);
        Check(await Eval(core, Dots) == "0", "Stapel: zwei Finger nach unten gehen zurück");

        // Danach laesst sich die Uhr wieder normal blaettern
        Check(await Eval(clock, "getComputedStyle(document.getElementById('pager')).overflowY") == "auto", "Stapel: die Uhr bleibt blätterbar");

        // Mit einem Finger (ohne skipPages) wird nichts zurueckgesetzt
        await clock.ExecuteScriptAsync("document.body.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, isPrimary: true, pointerType: 'touch' })); document.getElementById('pager').scrollTo({ top: 99999, behavior: 'instant' })");
        await Task.Delay(200);
        Vswipe(1, skipPages: false);
        await Task.Delay(1200);
        var top = int.Parse(await Eval(clock, Top));
        Check(await Eval(core, Dots) == "1" && top >= height / 2, "Stapel: Wischen mit einem Finger lässt die Seite der Uhr stehen", top.ToString());

        // Am Ende des Stapels wechselt nichts, die mitgescrollte Uhr muss trotzdem zurueck
        Vswipe(-1, skipPages: false);
        await Task.Delay(600);
        await clock.ExecuteScriptAsync("document.getElementById('pager').scrollTo({ top: 0, behavior: 'instant' }); document.body.dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, isPrimary: true, pointerType: 'touch' })); document.getElementById('pager').dispatchEvent(new PointerEvent('pointerdown', { bubbles: true, isPrimary: true, pointerType: 'touch' })); document.getElementById('pager').scrollTo({ top: 99999, behavior: 'instant' })");
        Vswipe(-1, skipPages: true);
        await Task.Delay(1200);
        Check(await Eval(core, Dots) == "0" && await Eval(clock, Top) == "0", "Stapel: zwei Finger am Ende des Stapels blättern die Uhr nicht weiter", await Eval(clock, Top));

        // Markierung in Ruhe: klein und blass, aber da
        await Task.Delay(2600);
        var rest = double.Parse(await Eval(core, "getComputedStyle(document.querySelector('.sdots')).opacity"), System.Globalization.CultureInfo.InvariantCulture);
        Check(rest is > .3 and < .9, "Stapel: Markierung bleibt in Ruhe sichtbar", rest.ToString());

        await AttentionAsync(t, clock, config, Vswipe);
    }

    /// <summary>Timer laeuft ab, waehrend die Uhr hinten im Stapel und auf einer anderen Seite liegt: Kachel kommt nach vorn und geht zurueck.</summary>
    private static async Task AttentionAsync(TestHost t, Microsoft.Web.WebView2.Core.CoreWebView2Frame clock, JsonNode config, Action<int, bool> vswipe)
    {
        var core = t.Core;
        const string page = "String(Math.round(-new DOMMatrix(getComputedStyle(document.getElementById('stage')).transform).m41 / innerWidth))";
        config["widgets"]!.AsArray().First(w => w!["id"]!.ToString() == "clock-1")!["settings"]!["timerPresets"] = "0.05";
        core.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = "config", ["config"] = config.DeepClone(), ["manifests"] = t.Manifests.DeepClone(),
            ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
        }.ToJsonString());
        await Task.Delay(500);
        await clock.ExecuteScriptAsync("document.querySelector('#tPresets [data-set=\"3\"]').click(); document.getElementById('tStart').click()");
        vswipe(1, true);
        await Task.Delay(500);
        core.PostWebMessageAsJson("""{ "type": "showPage", "index": 1 }""");
        await Task.Delay(700);
        Check(await Eval(core, page) == "1" && await Eval(core, Dots) == "1", "Timer: Ausgangslage, Uhr hinten im Stapel auf einer anderen Seite", await Eval(core, page) + await Eval(core, Dots));
        await Task.Delay(3500);
        Check(await Eval(core, page) == "0" && await Eval(core, Dots) == "0", "Timer: abgelaufen holt die Uhr nach vorn", await Eval(core, page) + "/" + await Eval(core, Dots));
        await clock.ExecuteScriptAsync("document.getElementById('tStart').click()");
        await Task.Delay(2000);
        Check(await Eval(core, page) == "1" && await Eval(core, Dots) == "1", "Timer: nach „Stopp“ geht es dorthin zurück, wo man war", await Eval(core, page) + "/" + await Eval(core, Dots));
    }

    /// <summary>Zwei Finger nebeneinander auf der Kachel der Uhr (640–1280), y = null beim Abheben.</summary>
    private static Task Touch(Microsoft.Web.WebView2.Core.CoreWebView2 core, string type, int? y, int fingers = 2)
    {
        var points = new JsonArray();
        if (y != null) foreach (var (id, x) in new[] { (1, 850), (2, 1050) }.Take(fingers)) points.Add(new JsonObject { ["x"] = x, ["y"] = y, ["id"] = id });
        return core.CallDevToolsProtocolMethodAsync("Input.dispatchTouchEvent", new JsonObject { ["type"] = type, ["touchPoints"] = points }.ToJsonString());
    }
}
