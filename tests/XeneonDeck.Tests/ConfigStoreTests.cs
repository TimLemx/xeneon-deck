using System.Text.Json.Nodes;
using XeneonDeck.Config;
using XeneonDeck.Core;

namespace XeneonDeck.Tests;

public class ConfigStoreTests
{
    private static ConfigStore Store(string file) => new(file) { SecretKeysOf = type => type == "spotify" ? ["clientSecret"] : [] };

    [Fact]
    public void OhneDatei_StandardlayoutWirdAngelegt()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "sub", "config.json");
        var store = Store(file);
        store.Load();
        Assert.True(File.Exists(file));
        Assert.NotEmpty(store.Widgets);
    }

    [Fact]
    public void Geheimnisse_StehenVerschluesseltAufDerPlatte_UndKommenImKlartextZurueck()
    {
        using var dir = new TempDir();
        var file = dir.File("config.json", """
            { "version": 2, "widgets": [ { "id": "sp-1", "type": "spotify", "settings": { "clientSecret": "s3cr3t", "clientId": "offen" } } ] }
            """);

        var store = Store(file);
        store.Load();   // schreibt sofort neu und verschluesselt dabei Klartext aus alten Dateien

        var onDisk = File.ReadAllText(file);
        Assert.DoesNotContain("s3cr3t", onDisk);
        Assert.Contains("offen", onDisk);

        var again = Store(file);
        again.Load();
        Assert.Equal("s3cr3t", again.Widgets.Single()["settings"]!["clientSecret"]!.GetValue<string>());
    }

    [Fact]
    public void KaputteDatei_WirdGesichertUndErsetzt()
    {
        using var dir = new TempDir();
        var file = dir.File("config.json", "{ kaputt");
        var store = Store(file);
        store.Load();
        Assert.Equal("{ kaputt", File.ReadAllText(file + ".defekt"));
        Assert.NotNull(JsonNode.Parse(File.ReadAllText(file)));
    }

    [Fact]
    public void Laden_RaeumtAuf_AlteBereicheUngueltigeUndDoppelteWidgets()
    {
        using var dir = new TempDir();
        var file = dir.File("config.json", """
            { "version": 2, "reserved": [ { "name": "x", "x": 0, "y": 0, "w": 80, "h": 80 } ], "pages": 99, "widgets": [
              { "id": "a", "type": "clock", "x": -5, "y": 10.6, "w": 0, "h": 720, "page": 40 },
              { "id": "a", "type": "clock" },
              { "type": "clock" },
              { "id": "b", "type": "spotify", "settings": "kaputt", "stack": 5 } ] }
            """);
        var store = Store(file);
        store.Load();
        Assert.Null(store.Root["reserved"]);
        Assert.Equal(12, store.Root["pages"]!.GetValue<int>());
        var ws = store.Widgets.ToList();
        Assert.Equal(["a", "b"], ws.Select(w => w["id"]!.GetValue<string>()));
        Assert.Equal(new Rectangle(0, 11, 1, 720), ws[0].Rect());
        Assert.Equal(11, ws[0]["page"]!.GetValue<int>());
        Assert.IsType<JsonObject>(ws[1]["settings"]);
        Assert.Null(ws[1]["stack"]);
    }

    [Fact]
    public void Replace_LehntVeraltetenStandAb_WennDerHostInzwischenGeaendertHat()
    {
        using var dir = new TempDir();
        var store = Store(Path.Combine(dir.Path, "config.json"));
        store.Load();
        var fromSettings = (JsonObject)store.Root.DeepClone();

        store.Update(r => r["blockMouse"] = false);   // z. B. Tray-Menue
        fromSettings["gap"] = 30;
        Assert.False(store.Replace((JsonObject)fromSettings.DeepClone()));
        Assert.False(store.BlockMouse);

        var current = (JsonObject)store.Root.DeepClone();
        current["gap"] = 30;
        Assert.True(store.Replace(current));
        Assert.Equal(30, store.Gap);
        Assert.False(store.BlockMouse);
    }

    [Fact]
    public void TileOf_ZiehtAbstandAbUndBegrenztAufDieFlaeche()
    {
        using var dir = new TempDir();
        var store = Store(Path.Combine(dir.Path, "config.json"));
        store.Replace(JsonNode.Parse("""{ "gap": 20, "widgets": [] }""")!.AsObject());
        var w = JsonNode.Parse("""{ "x": 2400, "y": 0, "w": 400, "h": 720 }""")!.AsObject();
        Assert.Equal(new Rectangle(2410, 10, 150, 700), store.TileOf(w, new Size(2560, 720)));
    }
}
