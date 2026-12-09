using System.Text.Json.Nodes;
using static XeneonDeck.WebTests.Program;
using static XeneonDeck.WebTests.TestHost;

namespace XeneonDeck.WebTests;

/// <summary>2) und 3): Speicher je Instanz und Widget-Typ, Angriffe aus einem Widget heraus, Kachel auf fremder Origin.</summary>
internal static class IsolationTests
{
    public static async Task RunAsync(TestHost t)
    {
        var hostMessages = t.HostMessages;
        var widgetRequests = t.WidgetRequests;
        var clock = t.Frame("clock")!;
        var sp = t.Frame("spotify")!;

        // 2) Speicher: je Instanz ein eigener Schluessel, je Widget-Typ ein eigener localStorage
        await clock.ExecuteScriptAsync("Deck.save('foo', 'bar')");
        Check(await Eval(clock, "String(localStorage.getItem('deck:clock-1:foo'))") == "\"bar\"" && await Eval(clock, "Deck.load('foo', '')") == "bar",
            "Deck.save/Deck.load: Wert unter der Instanz-Id");
        Check(await Eval(sp, "String(localStorage.getItem('deck:clock-1:foo'))") == "null", "Anderer Widget-Typ sieht die Daten nicht");

        // 3) Angriffe aus einem Widget (clock) heraus
        await clock.ExecuteScriptAsync("""
            window.__r = { fetch: 'offen', ready: 'keine Nachricht', host: 'kein chrome.webview' };
            fetch('/widgets/youtube/index.html').then(r => window.__r.fetch = r.status, e => window.__r.fetch = 'fehler');
            addEventListener('message', e => {
              if (e.data && e.data.type === 'deck:ready') window.__r.ready = 'deck:ready von ' + e.origin;
            });
            const w = document.createElement('iframe');
            w.src = 'https://youtube.widgets.xeneon.example/widgets/youtube/index.html';
            document.body.appendChild(w);
            try { if (window.chrome && chrome.webview) { chrome.webview.postMessage({ type: 'angriff' }); window.__r.host = 'gesendet'; } } catch (e) { }
            """);
        await Task.Delay(3000);
        var r = JsonNode.Parse(await Eval(clock, "JSON.stringify(window.__r)"))!;
        Check(r["fetch"]?.ToString() == "404", "Widget kann Dateien eines anderen Widgets nicht laden", r["fetch"]?.ToString() ?? "");
        Check(r["ready"]?.ToString() == "keine Nachricht", "Eingebettetes fremdes Widget spricht nicht mit dem Einbettenden", r["ready"]?.ToString() ?? "");
        Check(!hostMessages.Contains("angriff"), "Host nimmt keine Nachrichten aus Widgets an");

        // Kachel navigiert sich auf die Origin eines anderen Widget-Typs: die Shell hoert nicht mehr auf sie
        widgetRequests.Clear();
        await clock.ExecuteScriptAsync("location.href = 'https://youtube.widgets.xeneon.example/widgets/youtube/index.html'");
        await Task.Delay(2000);
        await clock.ExecuteScriptAsync("Deck.request({ type: 'umweg' })");
        await Task.Delay(600);
        Check(!widgetRequests.Any(x => x?["request"]?["type"]?.ToString() == "umweg"),
            "Shell ignoriert eine Kachel, die auf eine fremde Widget-Origin gewechselt ist");
    }
}
