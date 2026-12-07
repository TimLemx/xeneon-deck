using System.Text.Json.Nodes;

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
    public void Version1_FreierStreamDeckBereichWirdZumWidget()
    {
        using var dir = new TempDir();
        var file = dir.File("config.json", """
            { "widgets": [], "reserved": [ { "name": "Stream Deck", "x": 1840, "y": 0, "w": 720, "h": 720 } ] }
            """);
        var store = Store(file);
        store.Load();
        var w = Assert.Single(store.Widgets);
        Assert.Equal("streamdeck", w["type"]!.GetValue<string>());
        Assert.Equal(1840, ConfigStore.Int(w, "x"));
        Assert.Equal(2, store.Root["version"]!.GetValue<int>());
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
