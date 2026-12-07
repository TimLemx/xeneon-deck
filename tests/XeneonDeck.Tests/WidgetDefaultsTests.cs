using System.Text.Json.Nodes;

namespace XeneonDeck.Tests;

/// <summary>Einheitliches Aussehen (docs/DESIGN.md, Farben und Hintergrund): alle Widgets starten wie die Uhr.</summary>
public class WidgetDefaultsTests
{
    public static TheoryData<string> Manifests()
    {
        var data = new TheoryData<string>();
        foreach (var dir in Directory.GetDirectories(Repo.PathOf("web", "widgets")))
            if (File.Exists(Path.Combine(dir, "widget.json"))) data.Add(Path.GetFileName(dir));
        data.Add("../../templates/widget");
        return data;
    }

    [Theory]
    [MemberData(nameof(Manifests))]
    public void Hintergrund_WieDieUhr(string widget)
    {
        var props = JsonNode.Parse(File.ReadAllText(Repo.PathOf("web", "widgets", widget, "widget.json")))!["properties"]!.AsArray();
        JsonNode? Default(string key) => props.FirstOrDefault(p => p?["key"]?.ToString() == key)?["default"];
        Assert.Equal("#000000", Default("backgroundColor")?.ToString());
        Assert.Equal(45, Default("transparency")?.GetValue<int>());
    }
}
