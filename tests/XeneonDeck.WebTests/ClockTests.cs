using System.Text.Json.Nodes;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>Timer der Uhr: Zeit ueber den Ziffernblock eintippen, in jeder Kachelgroesse. Laedt die Shell dafuer neu.</summary>
internal static class ClockTests
{
    private const string Time = "document.getElementById('tTime').textContent";
    private const string Typed = "document.querySelector('.tpad-time').textContent";
    private const string Open = "String(getComputedStyle(document.getElementById('tPad')).visibility === 'visible')";

    public static async Task RunAsync(TestHost t)
    {
        var core = t.Core;
        t.Frames.Clear();
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(2500);
        await t.FindFramesAsync();
        if (t.Frame("clock") is not { } clock) { Check(false, "Timer: Uhr gefunden"); return; }
        // Vor der ersten weiteren Nachricht: schon die Einstellungen vom Start muessen ganz ankommen
        Check(await Eval(clock, "String(document.querySelectorAll('#tPresets button').length)") == "6", "Timer: Schnellwahl ist gleich nach dem Start da");
        await Resize(t, 560, 720);

        Task Tap(string selector) => clock.ExecuteScriptAsync($"document.querySelector('{selector}').click()");
        async Task Type(string digits) { foreach (var d in digits) await Tap($"[data-key=\"{d}\"]"); }

        // Passt alles in die Kachel? Tasten gross genug, nichts ragt heraus, Uhrzeit nicht breiter als ihr Platz
        const string fits = """
            (() => { const b = [...document.querySelectorAll('#tPad button')].map(x => x.getBoundingClientRect());
              const p = document.getElementById('tPad').getBoundingClientRect(), z = document.querySelector('.tpad-time');
              const small = b.filter(r => r.width < 55.5 || r.height < 55.5).length;
              const out = b.filter(r => r.left < p.left || r.right > p.right || r.top < p.top - .5 || r.bottom > p.bottom + .5).length;
              return 'klein ' + small + ', draussen ' + out + ', Zeit ' + (z.scrollWidth <= z.clientWidth + 1 ? 'passt' : z.scrollWidth + '>' + z.clientWidth); })()
            """;
        foreach (var (w, h) in new[] { (240, 400), (300, 300), (480, 280), (700, 180), (2560, 720), (560, 720) })   // zuletzt wieder die Ausgangsgroesse
        {
            await Resize(t, w, h);
            Check(await Eval(clock, "document.getElementById('tSub').textContent") == "Zeit eingeben", $"Timer: Hinweis auf den Ziffernblock bei {w}×{h}");
            await Tap("#tDial");
            await Type("123456");
            var s = await Eval(clock, fits);
            Check(await Eval(clock, Open) == "true" && s == "klein 0, draussen 0, Zeit passt", $"Timer: Ziffernblock passt bei {w}×{h}", s);
            await Tap(".tpad-cancel");
        }
        Check(await Eval(clock, Open) == "false" && await Eval(clock, Time) == "05:00", "Timer: Abbrechen lässt die Zeit, wie sie war", await Eval(clock, Time));
        Check(await Eval(clock, "String([...document.querySelectorAll('.tadj button, .tpre button')].filter(b => b.getBoundingClientRect().height >= 56).length)") == "10",
            "Timer: bei 560×720 sind Feinjustierung und Schnellwahl zu sehen");

        await Tap("#tDial");
        Check(await Eval(clock, "String(document.querySelector('[data-key=start]').disabled)") == "true", "Timer: ohne Eingabe kein Start");
        await Type("0139");
        await Tap("[data-key=back]");
        await Type("0");
        Check(await Eval(clock, Typed) == "01:30", "Timer: Ziffern rücken von rechts nach", await Eval(clock, Typed));
        await Tap("[data-key=start]");
        var running = await Eval(clock, Time);
        Check(running is "01:30" or "01:29" && await Eval(clock, "document.getElementById('tStartTxt').textContent") == "Pause" && await Eval(clock, Open) == "false",
            "Timer: Start im Ziffernblock startet die eingetippte Zeit", running);
        await Tap("#tDial");
        Check(await Eval(clock, Open) == "false", "Timer: laufender Timer wird nicht versehentlich überschrieben");
        await Tap("#tReset");

        await Resize(t, 240, 160);
        await Tap("#tDial");
        Check(await Eval(clock, Open) == "false" && await Eval(clock, "document.getElementById('tSub').textContent.trim()") == "", "Timer: zu kleine Kachel bietet keinen Ziffernblock an");
    }

    private static async Task Resize(TestHost t, int w, int h)
    {
        t.Core.PostWebMessageAsJson(new JsonObject
        {
            ["type"] = "config",
            ["config"] = new JsonObject
            {
                ["gap"] = 0, ["pages"] = 1,
                ["widgets"] = new JsonArray(new JsonObject { ["id"] = "clock-1", ["type"] = "clock", ["x"] = 0, ["y"] = 0, ["w"] = w, ["h"] = h, ["settings"] = new JsonObject() }),
            },
            ["manifests"] = t.Manifests.DeepClone(),
            ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
        }.ToJsonString());
        await Task.Delay(500);
    }
}
