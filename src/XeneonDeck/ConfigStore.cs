using System.Text.Json;
using System.Text.Json.Nodes;

namespace XeneonDeck;

/// <summary>
/// Haelt die Konfiguration als JSON. Die Web-Oberflaeche bearbeitet sie komplett;
/// der Host liest nur die Felder, die er selbst braucht.
/// </summary>
internal sealed class ConfigStore
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    private readonly string _file;

    /// <param name="file">Pfad der config.json (Standard: %APPDATA%\XeneonDeck\config.json; fuer Tests anders).</param>
    public ConfigStore(string? file = null) => _file = file ?? AppPaths.ConfigFile;

    public JsonObject Root { get; private set; } = Defaults();

    public string Display => Str("display") ?? "auto";
    public bool BlockMouse => Bool("blockMouse", true);
    public bool AlwaysOnTop => Bool("alwaysOnTop", false);

    /// <summary>Abstand zwischen den Kacheln in Edge-Pixeln (die Shell zieht ihn von jeder Kachel ab).</summary>
    public int Gap => Root["gap"] is JsonValue v && v.TryGetValue<double>(out var d) ? Math.Max(0, (int)Math.Round(d)) : 0;

    /// <summary>Raster des Layout-Editors in Edge-Pixeln.</summary>
    public int Grid => Root["grid"] is JsonValue v && v.TryGetValue<double>(out var d) && d > 0 ? (int)d : 80;

    /// <summary>Alle Widget-Eintraege der Konfiguration.</summary>
    public IEnumerable<JsonObject> Widgets => (Root["widgets"] as JsonArray)?.OfType<JsonObject>() ?? [];

    /// <summary>
    /// Einstellung eines Widgets: eigener Wert aus "settings", sonst der "default" aus dem Manifest.
    /// </summary>
    public static JsonNode? Setting(JsonObject widget, JsonObject? manifest, string key)
    {
        if (widget["settings"] is JsonObject s && s[key] is { } v) return v;
        return (manifest?["properties"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(p => p["key"] is JsonValue k && k.TryGetValue<string>(out var ks) && ks == key)?["default"];
    }

    /// <summary>Kachel eines Widgets auf dem Edge (Abstand abgezogen wie in der Shell), auf die Flaeche begrenzt.</summary>
    public Rectangle TileOf(JsonObject w, Size canvas)
    {
        var gap = Gap;
        return Rectangle.Intersect(new Rectangle(
            Int(w, "x") + gap / 2, Int(w, "y") + gap / 2, Int(w, "w") - gap, Int(w, "h") - gap),
            new Rectangle(Point.Empty, canvas));
    }

    /// <summary>Freie Bereiche einer Seite in Edge-Pixeln.</summary>
    public IReadOnlyList<Rectangle> ReservedOn(int page)
    {
        var list = new List<Rectangle>();
        if (Root["reserved"] is JsonArray arr)
            {
                foreach (var n in arr)
                {
                    if (n is not JsonObject o || Int(o, "page") != page) continue;
                    var r = new Rectangle(Int(o, "x"), Int(o, "y"), Int(o, "w"), Int(o, "h"));
                    if (r.Width > 0 && r.Height > 0) list.Add(r);
                }
            }
        return list;
    }

    /// <summary>
    /// Liefert zu einem Widget-Typ die Schluessel geheimer Einstellungen (im Manifest "secret": true
    /// oder Typ "spotify"). Diese Werte stehen verschluesselt (DPAPI) in config.json, im Speicher im Klartext.
    /// </summary>
    public Func<string, IReadOnlyCollection<string>>? SecretKeysOf { get; set; }

    public void Load()
    {
        try
        {
            if (File.Exists(_file))
            {
                if (JsonNode.Parse(File.ReadAllText(_file)) is JsonObject o)
                {
                    Root = o;
                    UnprotectSecrets(o);
                    Migrate(o);
                    // Immer neu schreiben: verschluesselt Geheimnisse aus aelteren, unverschluesselten Dateien
                    Save();
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("Konfiguration defekt, Sicherung angelegt: " + ex.Message);
            try { File.Copy(_file, _file + ".defekt", true); } catch { }
        }
        Root = Defaults();
        Save();
    }

    public void Replace(JsonObject next)
    {
        Root = next;
        Save();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_file))!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, WithProtectedSecrets().ToJsonString(Pretty));
            File.Move(tmp, _file, true);
        }
        catch (Exception ex)
        {
            Log.Write("Konfiguration konnte nicht gespeichert werden: " + ex.Message);
        }
    }

    /// <summary>Kopie von Root, in der die geheimen Widget-Einstellungen verschluesselt sind.</summary>
    private JsonObject WithProtectedSecrets()
    {
        var copy = (JsonObject)Root.DeepClone();
        if (SecretKeysOf == null || copy["widgets"] is not JsonArray arr) return copy;
        foreach (var w in arr.OfType<JsonObject>())
        {
            if (w["settings"] is not JsonObject s || w["type"] is not JsonValue tv || !tv.TryGetValue<string>(out var type)) continue;
            foreach (var key in SecretKeysOf(type))
            {
                if (s[key] is JsonValue v && v.TryGetValue<string>(out var plain) && plain.Length > 0)
                {
                    try { s[key] = SecureStore.Protect(plain); }
                    catch (Exception ex) { Log.Write($"Einstellung {key} nicht verschluesselt: {ex.Message}"); }
                }
            }
        }
        return copy;
    }

    /// <summary>Alle mit "dpapi:" verschluesselten Widget-Einstellungen entschluesseln (unabhaengig vom Manifest).</summary>
    private static void UnprotectSecrets(JsonObject root)
    {
        if (root["widgets"] is not JsonArray arr) return;
        foreach (var s in arr.OfType<JsonObject>().Select(w => w["settings"]).OfType<JsonObject>())
        {
            foreach (var (key, node) in s.ToList())
            {
                if (node is JsonValue v && v.TryGetValue<string>(out var text) && SecureStore.IsProtected(text))
                    s[key] = SecureStore.Unprotect(text) ?? "";
            }
        }
    }

    /// <summary>
    /// Version 1 -> 2: Windows-Hintergrund als Standard, und der freie Bereich fuer das
    /// Virtual Stream Deck wird zum Widget "streamdeck" (dockt das Fenster automatisch an).
    /// </summary>
    private static bool Migrate(JsonObject o)
    {
        var version = o["version"] is JsonValue v && v.TryGetValue<int>(out var n) ? n : 1;
        if (version >= 2) return false;

        o["backgroundMode"] ??= "wallpaper";
        o["backgroundDim"] ??= 15;
        o["backgroundBlur"] ??= 0;

        if (o["reserved"] is JsonArray reserved && o["widgets"] is JsonArray widgets)
        {
            foreach (var area in reserved.OfType<JsonObject>().ToList())
            {
                var name = area["name"]?.ToString() ?? "";
                if (!name.Contains("Stream Deck", StringComparison.OrdinalIgnoreCase)) continue;
                reserved.Remove(area);
                widgets.Add(new JsonObject
                {
                    ["id"] = "streamdeck-1",
                    ["type"] = "streamdeck",
                    ["x"] = Int(area, "x"), ["y"] = Int(area, "y"), ["w"] = Int(area, "w"), ["h"] = Int(area, "h"),
                    ["settings"] = new JsonObject(),
                });
                break;
            }
        }
        o["version"] = 2;
        return true;
    }

    private string? Str(string key) => Root[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private bool Bool(string key, bool fallback) => Root[key] is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    internal static int Int(JsonObject o, string key)
    {
        if (o[key] is not JsonValue v) return 0;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<double>(out var d)) return (int)Math.Round(d);
        return 0;
    }

    /// <summary>Startlayout fuer 2560x720: Uhr links, Spotify in der Mitte, rechts das Virtual Stream Deck.</summary>
    private static JsonObject Defaults() => (JsonObject)JsonNode.Parse("""
    {
      "version": 2,
      "display": "auto",
      "blockMouse": true,
      "alwaysOnTop": false,
      "backgroundMode": "wallpaper",
      "background": "#000000",
      "backgroundDim": 15,
      "backgroundBlur": 0,
      "gap": 12,
      "radius": 20,
      "widgets": [
        { "id": "clock-1",   "type": "clock",   "x": 0,   "y": 0, "w": 760,  "h": 720, "settings": {} },
        { "id": "spotify-1", "type": "spotify", "x": 760, "y": 0, "w": 1200, "h": 720, "settings": {} },
        { "id": "streamdeck-1", "type": "streamdeck", "x": 1960, "y": 0, "w": 600, "h": 720, "settings": {} }
      ],
      "reserved": [

      ]
    }
    """)!;
}
