using System.Text.Json.Nodes;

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

    [Fact]
    public void Scan_LiestBeideOrdner_UndDerErsteGewinnt()
    {
        using var bundled = new TempDir();
        using var user = new TempDir();
        bundled.File("clock/widget.json", """{ "name": "Uhr (mitgeliefert)" }""");
        user.File("clock/widget.json", """{ "name": "Uhr (eigene)" }""");
        user.File("notes/widget.json", Manifest);

        var snap = WidgetCatalog.Scan(bundled.Path, user.Path);

        Assert.Equal("Uhr (mitgeliefert)", snap.Manifests["clock"]?["name"]?.GetValue<string>());
        Assert.Equal(Path.Combine(bundled.Path, "clock"), snap.Folders["clock"]);
        Assert.Equal(Path.Combine(user.Path, "notes"), snap.Folders["notes"]);
    }

    [Fact]
    public void Scan_UeberspringtAbgeschalteteUngueltigeUndKaputteWidgets()
    {
        using var dir = new TempDir();
        dir.File("_aus/widget.json", Manifest);
        dir.File(".versteckt/widget.json", Manifest);
        dir.File("Gross/widget.json", Manifest);
        dir.File("kaputt/widget.json", "{ kein json");
        dir.File("ohne-manifest/index.html", "");
        dir.File("zu-neu/widget.json", $$"""{ "name": "x", "api": {{WidgetCatalog.ApiVersion + 1}} }""");
        dir.File("passt/widget.json", $$"""{ "name": "x", "api": {{WidgetCatalog.ApiVersion}} }""");

        var snap = WidgetCatalog.Scan(dir.Path, Path.Combine(dir.Path, "gibt-es-nicht"));

        Assert.Equal(["passt"], snap.Manifests.Select(p => p.Key));
    }

    // ---------------------------------------------------------------- Dateien ausliefern

    private static string? Resolve(TempDir web, string url, Dictionary<string, string> folders) =>
        WidgetCatalog.ResolveFile(new Uri(url), Path.Combine(web.Path, "shared"), t => folders.GetValueOrDefault(t));

    private static (TempDir Web, Dictionary<string, string> Folders) Setup()
    {
        var web = new TempDir();
        web.File("shared/deck.js", "");
        web.File("shared/migrate.html", "");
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
    [InlineData("https://widgets.xeneon.example/shared/migrate.html", "shared/migrate.html")]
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
    // Alte gemeinsame Origin: nur noch die Umzugsseite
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
    public void MitgelieferteWidgets_SindAlleGueltig()
    {
        var dir = Repo.PathOf("web", "widgets");
        var folders = Directory.GetDirectories(dir).Select(Path.GetFileName).Where(n => !n!.StartsWith('_')).ToList();
        var snap = WidgetCatalog.Scan(dir);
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
        Assert.Contains($"var WIDGET_DOMAIN = '{WidgetCatalog.Domain}';", File.ReadAllText(Repo.PathOf("web", "shell", "index.html")));
        Assert.Contains($".{WidgetCatalog.Domain}/widgets/", File.ReadAllText(Repo.PathOf("web", "settings", "settings.js")));
    }
}
