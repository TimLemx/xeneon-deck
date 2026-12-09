using System.IO.Compression;
using System.Text;
using XeneonDeck.Widgets;

namespace XeneonDeck.Tests;

public class WidgetInstallerTests
{
    private const string Manifest = """{ "name": "Notizen" }""";

    /// <summary>ZIP mit den angegebenen Eintraegen (Pfad -> Inhalt) anlegen.</summary>
    private static string Zip(TempDir dir, string fileName, params (string Path, string Content)[] entries)
    {
        var path = System.IO.Path.Combine(dir.Path, fileName);
        using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, content) in entries)
        {
            using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
            w.Write(content);
        }
        return path;
    }

    private static WidgetInstaller.Result Install(string zip, string userDir, params string[] bundled) =>
        WidgetInstaller.InstallZip(zip, userDir, t => bundled.Contains(t));

    [Fact]
    public void ZipMitOrdner_TypIstOrdnername()
    {
        using var dir = new TempDir();
        var user = System.IO.Path.Combine(dir.Path, "widgets");
        var zip = Zip(dir, "egal.zip", ("notes/widget.json", Manifest), ("notes/index.html", "<p>"), ("notes/img/a.svg", "<svg/>"));

        var r = Install(zip, user);

        Assert.True(r.Ok, r.Message);
        Assert.Equal("notes", r.Type);
        Assert.False(r.Updated);
        Assert.Contains("Notizen", r.Message);
        Assert.True(File.Exists(System.IO.Path.Combine(user, "notes", "img", "a.svg")));
        Assert.Equal(["notes"], Directory.GetDirectories(user).Select(System.IO.Path.GetFileName));   // kein Rest vom Entpacken
        Assert.Equal(["notes"], WidgetCatalog.Scan(System.IO.Path.Combine(dir.Path, "leer"), user).UserTypes);
    }

    [Theory]
    [InlineData("notes.zip", "notes")]
    [InlineData("Mein Widget (1).zip", "mein-widget")]
    [InlineData("Wetter_Station.zip", "wetter-station")]
    public void ZipOhneOrdner_TypAusDateiname(string fileName, string type)
    {
        using var dir = new TempDir();
        var user = System.IO.Path.Combine(dir.Path, "widgets");
        var r = Install(Zip(dir, fileName, ("widget.json", Manifest), ("index.html", "")), user);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(type, r.Type);
        Assert.True(File.Exists(System.IO.Path.Combine(user, type, "index.html")));
    }

    [Fact]
    public void VorhandenesEigenesWidget_WirdErsetzt()
    {
        using var dir = new TempDir();
        var user = System.IO.Path.Combine(dir.Path, "widgets");
        dir.File("widgets/notes/alt.txt", "alt");
        var r = Install(Zip(dir, "notes.zip", ("widget.json", Manifest), ("index.html", "neu")), user);
        Assert.True(r.Ok, r.Message);
        Assert.True(r.Updated);
        Assert.False(File.Exists(System.IO.Path.Combine(user, "notes", "alt.txt")));
        Assert.Equal("neu", File.ReadAllText(System.IO.Path.Combine(user, "notes", "index.html")));
    }

    [Fact]
    public void MitgelieferterTyp_WirdNichtUeberschrieben()
    {
        using var dir = new TempDir();
        var user = System.IO.Path.Combine(dir.Path, "widgets");
        var r = Install(Zip(dir, "x.zip", ("twitch/widget.json", Manifest), ("twitch/index.html", "")), user, "twitch");
        Assert.False(r.Ok);
        Assert.Contains("mitgeliefertes", r.Message);
        Assert.False(Directory.Exists(System.IO.Path.Combine(user, "twitch")));
    }

    [Theory]
    [InlineData("Pfad-Ausbruch", "notes/../../boese.txt")]
    [InlineData("Pfad-Ausbruch mit Backslash", "notes\\..\\..\\boese.txt")]
    public void ManipulierteZip_WirdAbgelehnt_UndHinterlaesstNichts(string _, string evil)
    {
        using var dir = new TempDir();
        var user = System.IO.Path.Combine(dir.Path, "widgets");
        var r = Install(Zip(dir, "x.zip", ("notes/widget.json", Manifest), ("notes/index.html", ""), (evil, "x")), user);
        Assert.False(r.Ok);
        Assert.False(File.Exists(System.IO.Path.Combine(dir.Path, "boese.txt")));
        Assert.Empty(Directory.GetFileSystemEntries(user));
    }

    [Theory]
    [InlineData("keine widget.json", "keine widget.json")]
    [InlineData("zwei", "mehrere Widgets")]
    [InlineData("ohne index", "index.html fehlt")]
    [InlineData("Gross", "kein gültiger Widget-Name")]
    [InlineData("kaputt", "JSON")]
    public void UngueltigeZip_VerstaendlicheMeldung(string fall, string meldung)
    {
        using var dir = new TempDir();
        var user = System.IO.Path.Combine(dir.Path, "widgets");
        var zip = fall switch
        {
            "keine widget.json" => Zip(dir, "a.zip", ("index.html", "")),
            "zwei" => Zip(dir, "a.zip", ("a/widget.json", Manifest), ("a/index.html", ""), ("b/widget.json", Manifest), ("b/index.html", "")),
            "ohne index" => Zip(dir, "a.zip", ("widget.json", Manifest)),
            "Gross" => Zip(dir, "a.zip", ("Gross/widget.json", Manifest), ("Gross/index.html", "")),
            _ => Zip(dir, "a.zip", ("widget.json", "{ kaputt"), ("index.html", "")),
        };
        var r = Install(zip, user);
        Assert.False(r.Ok);
        Assert.Contains(meldung, r.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void KeineZip_VerstaendlicheMeldung()
    {
        using var dir = new TempDir();
        var r = Install(dir.File("x.zip", "kein zip"), System.IO.Path.Combine(dir.Path, "widgets"));
        Assert.False(r.Ok);
        Assert.Contains("keine gültige ZIP", r.Message);
    }

    [Fact]
    public void Entfernen_NurEigeneUndGueltigeTypen()
    {
        using var dir = new TempDir();
        var user = System.IO.Path.Combine(dir.Path, "widgets");
        dir.File("widgets/notes/widget.json", Manifest);
        dir.File("geheim.txt", "x");

        Assert.False(WidgetInstaller.Remove("..", user).Ok);
        Assert.False(WidgetInstaller.Remove("gibt-es-nicht", user).Ok);
        Assert.True(File.Exists(System.IO.Path.Combine(dir.Path, "geheim.txt")));

        Assert.True(WidgetInstaller.Remove("notes", user).Ok);
        Assert.False(Directory.Exists(System.IO.Path.Combine(user, "notes")));
    }
}
