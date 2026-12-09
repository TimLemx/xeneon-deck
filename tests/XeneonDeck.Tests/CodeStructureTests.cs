using System.Text.RegularExpressions;

namespace XeneonDeck.Tests;

/// <summary>
/// Regeln fuer den Aufbau des Host-Codes (docs/ARCHITECTURE.md, "Rules for the code structure"):
/// Namespace = Ordner, eine Klasse pro Datei mit dem Namen der Datei, keine Datei ueber 500 Zeilen,
/// nur App/ benutzt den Namespace XeneonDeck.App.
/// </summary>
public partial class CodeStructureTests
{
    private const int MaxLines = 500;

    public static TheoryData<string> SourceFiles()
    {
        var root = Repo.PathOf("src", "XeneonDeck");
        var data = new TheoryData<string>();
        foreach (var file in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(root, file);
            if (rel.StartsWith("bin" + Path.DirectorySeparatorChar) || rel.StartsWith("obj" + Path.DirectorySeparatorChar)) continue;
            data.Add(rel);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(SourceFiles))]
    public void Namespace_FolgtDemOrdner(string rel)
    {
        var folder = Path.GetDirectoryName(rel) ?? "";
        var expected = "XeneonDeck" + (folder.Length > 0 ? "." + folder.Replace(Path.DirectorySeparatorChar, '.') : "");
        Assert.Equal(expected, NamespaceOf(Read(rel)));
        // Nichts liegt direkt unter src/XeneonDeck/: jede Datei gehoert zu einem Bereich
        Assert.NotEqual("", folder);
    }

    [Theory]
    [MemberData(nameof(SourceFiles))]
    public void EineKlasseProDatei_MitDemNamenDerDatei(string rel)
    {
        // Neben der Hauptklasse duerfen nur kleine Records und Ausnahmen stehen, die zu ihr gehoeren
        var main = TopLevelTypes(Read(rel))
            .Where(t => t.Kind != "record" && !t.Base.EndsWith("Exception", StringComparison.Ordinal))
            .Select(t => t.Name)
            .ToList();
        Assert.True(main.Count <= 1, $"{rel}: mehrere Klassen ({string.Join(", ", main)}), jede in eine eigene Datei");
        if (main.Count == 1) Assert.Equal(Path.GetFileNameWithoutExtension(rel), main[0]);
    }

    [Theory]
    [MemberData(nameof(SourceFiles))]
    public void NurAppKenntApp(string rel)
    {
        // App/ steuert alles; die anderen Bereiche haengen nie von ihr ab (sonst wird TrayApp wieder zum Knoten)
        if (rel.StartsWith("App" + Path.DirectorySeparatorChar)) return;
        Assert.DoesNotContain("using XeneonDeck.App;", Read(rel));
    }

    [Theory]
    [MemberData(nameof(SourceFiles))]
    public void KeineDateiUeber500Zeilen(string rel)
    {
        var lines = Read(rel).Split('\n').Length;
        Assert.True(lines <= MaxLines, $"{rel}: {lines} Zeilen. Die Klasse hat zu viele Aufgaben: in eigene Klassen aufteilen (nicht per partial).");
    }

    private static string Read(string rel) => File.ReadAllText(Path.Combine(Repo.PathOf("src", "XeneonDeck"), rel));

    private static string? NamespaceOf(string code) => FileNamespace().Match(code) is { Success: true } m ? m.Groups[1].Value : null;

    private static IEnumerable<(string Kind, string Name, string Base)> TopLevelTypes(string code) =>
        TopLevelType().Matches(code).Select(m => (m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value.Trim()));

    [GeneratedRegex(@"^namespace\s+([\w.]+)\s*;", RegexOptions.Multiline)]
    private static partial Regex FileNamespace();

    // Typen ohne Einrueckung = oberste Ebene (verschachtelte Typen sind eingerueckt)
    [GeneratedRegex(@"^(?:internal|public)\s+(?:(?:static|sealed|abstract|partial|readonly)\s+)*(class|record|interface|enum|struct)\s+(\w+)[^:\r\n{]*(?::\s*([\w.]+))?", RegexOptions.Multiline)]
    private static partial Regex TopLevelType();
}
