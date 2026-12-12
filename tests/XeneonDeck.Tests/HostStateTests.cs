using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using XeneonDeck.App;
using XeneonDeck.Config;
using XeneonDeck.Edge;
using XeneonDeck.Integrations;
using XeneonDeck.Update;
using XeneonDeck.Web;
using XeneonDeck.Widgets;

namespace XeneonDeck.Tests;

public class HostStateTests
{
    /// <summary>Steht fuer Twitch: Token nur fuer das Widget, nie fuer die Einstellungsseite.</summary>
    private sealed class FakeTwitch : IHostIntegration
    {
        public string? Name => "twitch";
        public event Action? Changed { add { } remove { } }
        public JsonNode? StateFor(string widgetId, bool forSettings) =>
            forSettings ? new JsonObject { ["login"] = "ich" } : new JsonObject { ["login"] = "ich", ["token"] = "geheim" };
        public void Dispose() { }
    }

    [Fact]
    public void Einstellungen_BekommenKeineTokens()
    {
        using var dir = new TempDir();
        WebHost.WebRoot = Repo.PathOf("web");
        WidgetCatalog.UserDir = Path.Combine(dir.Path, "widgets");
        WidgetCatalog.Invalidate();
        var config = new ConfigStore(dir.File("config.json", """{ "version": 2, "widgets": [ { "id": "tw-1", "type": "twitch" } ] }"""));
        config.Load();
        // Ohne Konstruktor: der wuerde Maus-Haken und Touch-Erkennung des Systems starten. Reicht fuer "kein Edge gefunden".
        var edge = (EdgeDisplay)RuntimeHelpers.GetUninitializedObject(typeof(EdgeDisplay));
        using var update = new UpdateService(config, new SynchronizationContext());
        var state = new HostState(config, edge, [new FakeTwitch()], update);

        Assert.Equal("geheim", state.ForEdge()["native"]!["tw-1"]!["twitch"]!["token"]!.GetValue<string>());
        foreach (var msg in new[] { state.ForSettings(), state.StatusForSettings() })
        {
            Assert.Equal("ich", msg["native"]!["tw-1"]!["twitch"]!["login"]!.GetValue<string>());
            Assert.DoesNotContain("geheim", msg.ToJsonString());
        }
    }
}
