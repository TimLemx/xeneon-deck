using System.Text.Json.Nodes;
using XeneonDeck.Widgets;

namespace XeneonDeck.Tests;

public class WidgetCatalogTests
{
    private const string Manifest = """{ "name": "Test" }""";

    [Theory]
    [InlineData("clock", true)]
    [InlineData("mein-widget", true)]
    [InlineData("a1", true)]
    [InlineData("Clock", false)]
    [InlineData("-clock", false)]
    [InlineData("clock-", false)]
    [InlineData("mein_widget", false)]
    [InlineData("", false)]
    public void IsValidType(string name, bool valid) => Assert.Equal(valid, WidgetCatalog.IsValidType(name));

    private static void Widget(TempDir dir, string folder, string manifest = Manifest, bool index = true)
    {
        dir.File(folder + "/widget.json", manifest);
        if (index) dir.File(folder + "/index.html", "");
    }

    [Fact]
    public void Scan_LiestBeideOrdner_UndDasMitgelieferteGewinnt()
    {
        using var bundled = new TempDir();
        using var user = new TempDir();
        Widget(bundled, "clock", """{ "name": "Uhr (mitgeliefert)" }""");
        Widget(user, "clock", """{ "name": "Uhr (eigene)" }""");
        Widget(user, "notes");

        var snap = WidgetCatalog.Scan(bundled.Path, user.Path);

        Assert.Equal("Uhr (mitgeliefert)", snap.Manifests["clock"]?["name"]?.GetValue<string>());
        Assert.Equal(Path.Combine(bundled.Path, "clock"), snap.Folders["clock"]);
        Assert.Equal(Path.Combine(user.Path, "notes"), snap.Folders["notes"]);
        Assert.Equal(["notes"], snap.UserTypes);
        var p = Assert.Single(snap.Problems);
        Assert.True(p.User);
        Assert.Contains("mitgeliefertes Widget", p.Reason);
    }

    [Fact]
    public void Scan_UeberspringtAbgeschalteteUngueltigeUndKaputteWidgets_MitGrund()
    {
        using var dir = new TempDir();
        Widget(dir, "_aus");
        Widget(dir, ".versteckt");
        Widget(dir, "Gross");
        Widget(dir, "kaputt", "{ kein json");
        Widget(dir, "ohne-index", Manifest, index: false);
        dir.File("ohne-manifest/index.html", "");
        Widget(dir, "zu-tief/zu-tief");
        Widget(dir, "zu-neu", $$"""{ "name": "x", "api": {{WidgetCatalog.ApiVersion + 1}} }""");
        Widget(dir, "passt", $$"""{ "name": "x", "api": {{WidgetCatalog.ApiVersion}} }""");

        var snap = WidgetCatalog.Scan(Path.Combine(dir.Path, "gibt-es-nicht"), dir.Path);

        Assert.Equal(["passt"], snap.Manifests.Select(p => p.Key));
        string Reason(string folder) => snap.Problems.Single(p => Path.GetFileName(p.Folder) == folder).Reason;
        Assert.Contains("ungültig", Reason("Gross"));
        Assert.Contains("fehlerhaft", Reason("kaputt"));
        Assert.Contains("index.html", Reason("ohne-index"));
        Assert.Contains("Keine widget.json", Reason("ohne-manifest"));
        Assert.Contains("eine Ebene zu tief", Reason("zu-tief"));
        Assert.Contains("Widget-API", Reason("zu-neu"));
        Assert.DoesNotContain(snap.Problems, p => p.Folder.Contains("_aus") || p.Folder.Contains(".versteckt"));
    }

    // ---------------------------------------------------------------- Dateien ausliefern

    private static string? Resolve(TempDir web, string url, Dictionary<string, string> folders) =>
        WidgetCatalog.ResolveFile(new Uri(url), Path.Combine(web.Path, "shared"), t => folders.GetValueOrDefault(t));

    private static (TempDir Web, Dictionary<string, string> Folders) Setup()
    {
        var web = new TempDir();
        web.File("shared/deck.js", "");
        web.File("widgets/clock/index.html", "");
        web.File("widgets/clock/img/icon.svg", "");
        web.File("widgets/spotify/index.html", "");
        web.File("geheim.txt", "");
        return (web, new()
        {
            ["clock"] = Path.Combine(web.Path, "widgets", "clock"),
            ["spotify"] = Path.Combine(web.Path, "widgets", "spotify"),
        });
    }

    [Theory]
    [InlineData("https://clock.widgets.xeneon.example/widgets/clock/index.html", "widgets/clock/index.html")]
    [InlineData("https://clock.widgets.xeneon.example/widgets/clock/img/icon.svg", "widgets/clock/img/icon.svg")]
    [InlineData("https://clock.widgets.xeneon.example/shared/deck.js", "shared/deck.js")]
    [InlineData("https://clock.widgets.xeneon.example/shared/deck.js?v=2", "shared/deck.js")]
    public void ResolveFile_Erlaubt(string url, string expected)
    {
        var (web, folders) = Setup();
        using (web) Assert.Equal(Path.Combine(web.Path, expected.Replace('/', Path.DirectorySeparatorChar)), Resolve(web, url, folders));
    }

    [Theory]
    // Dateien eines anderen Widgets ueber die eigene Origin (sonst liefe fremder Code mit fremden Daten)
    [InlineData("https://clock.widgets.xeneon.example/widgets/spotify/index.html")]
    // Ausbruch aus dem Widget- bzw. shared-Ordner
    [InlineData("https://clock.widgets.xeneon.example/widgets/clock/%2e%2e/spotify/index.html")]
    [InlineData("https://clock.widgets.xeneon.example/widgets/clock/..%2f..%2fgeheim.txt")]
    [InlineData("https://clock.widgets.xeneon.example/widgets/clock/..%5c..%5cgeheim.txt")]
    [InlineData("https://clock.widgets.xeneon.example/shared/..%2fgeheim.txt")]
    [InlineData("https://clock.widgets.xeneon.example/geheim.txt")]
    // Fehlende Datei, unbekannter Typ, ungueltiger Hostname
    [InlineData("https://clock.widgets.xeneon.example/widgets/clock/fehlt.html")]
    [InlineData("https://weather.widgets.xeneon.example/widgets/weather/index.html")]
    [InlineData("https://a.b.widgets.xeneon.example/shared/deck.js")]
    // Der Widget-Domain selbst gehoert keine Origin
    [InlineData("https://widgets.xeneon.example/widgets/clock/index.html")]
    [InlineData("https://widgets.xeneon.example/shared/deck.js")]
    // Fremde Hosts
    [InlineData("https://deck.xeneon.example/shared/deck.js")]
    [InlineData("https://clock.widgets.xeneon.example.evil.com/shared/deck.js")]
    public void ResolveFile_Verweigert(string url)
    {
        var (web, folders) = Setup();
        using (web) Assert.Null(Resolve(web, url, folders));
    }

    // ---------------------------------------------------------------- Mitgelieferte Dateien

    [Fact]
    public void SecretKeysOf_FindetGeheimeEigenschaften()
    {
        var manifest = JsonNode.Parse("""
            { "properties": [
              { "key": "name", "type": "text" },
              { "key": "passwort", "type": "text", "secret": true },
              { "key": "konto", "type": "spotify" },
              { "key": "offen", "type": "text", "secret": false } ] }
            """);
        Assert.Equal(["passwort", "konto"], WidgetCatalog.SecretKeysOf(manifest));
        Assert.Empty(WidgetCatalog.SecretKeysOf(null));
        // Das Spotify-Widget speichert seinen Verbindungscode (mit Secret und Token) verschluesselt
        var spotify = WidgetCatalog.Scan(Repo.PathOf("web", "widgets")).Manifests["spotify"];
        Assert.Contains("spotifyCode", WidgetCatalog.SecretKeysOf(spotify));
    }

    [Fact]
    public void MitgelieferteWidgets_SindAlleGueltig()
    {
        var dir = Repo.PathOf("web", "widgets");
        var folders = Directory.GetDirectories(dir).Select(Path.GetFileName).Where(n => !n!.StartsWith('_')).ToList();
        var snap = WidgetCatalog.Scan(dir);
        Assert.Empty(snap.Problems);
        Assert.Equal(folders.Order(), snap.Manifests.Select(p => p.Key).Order());
        foreach (var (type, m) in snap.Manifests)
        {
            Assert.False(string.IsNullOrWhiteSpace(m?["name"]?.GetValue<string>()), $"{type}: name fehlt");
            Assert.True(File.Exists(Path.Combine(dir, type, "index.html")), $"{type}: index.html fehlt");
        }
    }

    [Fact]
    public void Vorlage_IstGueltigesManifest()
    {
        var m = JsonNode.Parse(File.ReadAllText(Repo.PathOf("templates", "widget", "widget.json")))!.AsObject();
        var keys = m["properties"]!.AsArray().Select(p => p!["key"]!.GetValue<string>()).ToList();
        Assert.Contains("transparency", keys);
        Assert.Contains("textColor", keys);
        Assert.Contains("accentColor", keys);
        Assert.Contains("backgroundColor", keys);
    }

    [Fact]
    public void ApiVersion_PasstZuDeckJs()
    {
        var js = File.ReadAllText(Repo.PathOf("web", "shared", "deck.js"));
        Assert.Contains($"var API_VERSION = {WidgetCatalog.ApiVersion};", js);
    }

    [Fact]
    public void WidgetDomain_PasstZuShellUndEinstellungen()
    {
        Assert.Contains($"var WIDGET_DOMAIN = '{WidgetCatalog.Domain}';", File.ReadAllText(Repo.PathOf("web", "shell", "shell.js")));
        Assert.Contains($".{WidgetCatalog.Domain}/widgets/", File.ReadAllText(Repo.PathOf("web", "settings", "model.js")));
    }
}
