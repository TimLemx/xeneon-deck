using System.Text.Json;
using System.Text.Json.Nodes;
using XeneonDeck.Edge;

namespace XeneonDeck.Config;

/// <summary>
/// Haelt die Konfiguration als JSON. Die Einstellungsseite bearbeitet sie komplett;
/// der Host liest nur die Felder, die er selbst braucht. Format und Regeln: docs/ARCHITECTURE.md#configuration.
/// </summary>
internal sealed class ConfigStore
{
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    private const int MaxPages = 12;

    private readonly string _file;

    /// <param name="file">Pfad der config.json (Standard: %APPDATA%\XeneonDeck\config.json; fuer Tests anders).</param>
    public ConfigStore(string? file = null) => _file = file ?? AppPaths.ConfigFile;

    public JsonObject Root { get; private set; } = Defaults();

    public string Display => Root["display"].Str() ?? "auto";
    public bool BlockMouse => Root["blockMouse"].Bool(true);
    public bool AlwaysOnTop => Root["alwaysOnTop"].Bool();
    public bool MouseButton => Root["mouseButton"].Bool(true);
    public string? MouseButtonCorner => Root["mouseButtonCorner"].Str();

    /// <summary>Tastenkuerzel zum Umschalten der Maus-Sperre (Format: <see cref="GlobalHotkey.TryParse"/>), leer = aus.</summary>
    public string MouseHotkey => Root["mouseHotkey"].Str() ?? "Ctrl+Alt+D";

    /// <summary>Neue Versionen von GitHub selbst installieren (Standard an).</summary>
    public bool AutoUpdate => Root["autoUpdate"].Bool(true);

    /// <summary>Abstand zwischen den Kacheln in Edge-Pixeln (die Shell zieht ihn von jeder Kachel ab).</summary>
    public int Gap => Math.Max(0, Root["gap"].Int());

    /// <summary>Raster des Layout-Editors in Edge-Pixeln.</summary>
    public int Grid => Root["grid"].Int() is > 0 and var g ? g : 80;

    /// <summary>Stand der Aenderungen, die der Host selbst gemacht hat (siehe <see cref="Replace"/>).</summary>
    public int Revision => Root["rev"].Int();

    /// <summary>Alle Widget-Eintraege der Konfiguration.</summary>
    public IEnumerable<JsonObject> Widgets => (Root["widgets"] as JsonArray)?.OfType<JsonObject>() ?? [];

    /// <summary>Einstellung eines Widgets: eigener Wert aus "settings", sonst der "default" aus dem Manifest.</summary>
    public static JsonNode? Setting(JsonObject widget, JsonObject? manifest, string key)
    {
        if (widget["settings"] is JsonObject s && s[key] is { } v) return v;
        return (manifest?["properties"] as JsonArray)?.OfType<JsonObject>()
            .FirstOrDefault(p => p["key"].Str() == key)?["default"];
    }

    /// <summary>Kachel eines Widgets auf dem Edge (Abstand abgezogen wie in der Shell), auf die Flaeche begrenzt.</summary>
    public Rectangle TileOf(JsonObject w, Size canvas)
    {
        var gap = Gap;
        var r = w.Rect();
        return Rectangle.Intersect(new Rectangle(r.X + gap / 2, r.Y + gap / 2, r.Width - gap, r.Height - gap),
            new Rectangle(Point.Empty, canvas));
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
            if (File.Exists(_file) && JsonNode.Parse(File.ReadAllText(_file)) is JsonObject o)
            {
                UnprotectSecrets(o);
                Root = Normalize(o);
                // Immer neu schreiben: verschluesselt Geheimnisse aus aelteren, unverschluesselten Dateien
                Save();
                return;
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

    /// <summary>
    /// Ganze Konfiguration von der Einstellungsseite uebernehmen. Abgelehnt (false), wenn sie auf einem Stand
    /// beruht, den der Host inzwischen selbst geaendert hat ("rev" kleiner): sonst ginge diese Aenderung verloren.
    /// </summary>
    public bool Replace(JsonObject next)
    {
        if (next["rev"].Int() != Revision) return false;
        Root = Normalize(next);
        Save();
        return true;
    }

    /// <summary>Aenderung durch den Host selbst (Tray-Menue, Stream-Deck-Kachel): erhoeht "rev" und speichert.</summary>
    public void Update(Action<JsonObject> change)
    {
        change(Root);
        Root["rev"] = Revision + 1;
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

    /// <summary>
    /// Haelt die Felder, die Host und Shell lesen, in gueltigen Grenzen: Widgets brauchen eine eindeutige id und
    /// einen Typ, Geometrie und Seite sind ganze Zahlen. Unbekannte Felder bleiben erhalten (die Shell liest sie).
    /// </summary>
    internal static JsonObject Normalize(JsonObject o)
    {
        o.Remove("reserved");   // alte "freie Bereiche", nicht mehr unterstuetzt
        o["version"] = 2;
        o["rev"] = Math.Max(0, o["rev"].Int());
        o["pages"] = Math.Clamp(o["pages"].Int(1), 1, MaxPages);
        if (o["gap"] is not null) o["gap"] = Math.Clamp(o["gap"].Int(), 0, 200);
        if (o["grid"] is not null) o["grid"] = Math.Clamp(o["grid"].Int(80), 10, 720);
        if (o["mouseHotkey"].Str() is not "" and var hotkey && !GlobalHotkey.TryParse(hotkey ?? "", out _, out _)) o.Remove("mouseHotkey");

        var widgets = new JsonArray();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in (o["widgets"] as JsonArray)?.OfType<JsonObject>().ToList() ?? [])
        {
            var id = w["id"].Str();
            if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(w["type"].Str()) || !ids.Add(id))
            {
                // Nur id und Typ protokollieren: settings enthaelt Geheimnisse im Klartext
                Log.Write($"Ungueltiger Widget-Eintrag verworfen (id '{id}', Typ '{w["type"].Str()}')");
                continue;
            }
            w.Parent?.AsArray().Remove(w);
            w["x"] = Math.Max(0, w["x"].Int());
            w["y"] = Math.Max(0, w["y"].Int());
            w["w"] = Math.Max(1, w["w"].Int(1));
            w["h"] = Math.Max(1, w["h"].Int(1));
            w["page"] = Math.Clamp(w["page"].Int(), 0, MaxPages - 1);
            if (w["settings"] is not JsonObject) w["settings"] = new JsonObject();
            if (w["stack"] is not null && w["stack"].Str() is null) w.Remove("stack");
            widgets.Add(w);
        }
        o["widgets"] = widgets;
        return o;
    }

    /// <summary>Kopie von Root, in der die geheimen Widget-Einstellungen verschluesselt sind.</summary>
    private JsonObject WithProtectedSecrets()
    {
        var copy = (JsonObject)Root.DeepClone();
        if (SecretKeysOf == null || copy["widgets"] is not JsonArray arr) return copy;
        foreach (var w in arr.OfType<JsonObject>())
        {
            if (w["settings"] is not JsonObject s || w["type"].Str() is not { } type) continue;
            foreach (var key in SecretKeysOf(type))
            {
                if (s[key].Str() is { Length: > 0 } plain)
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
                if (node.Str() is { } text && SecureStore.IsProtected(text))
                    s[key] = SecureStore.Unprotect(text) ?? "";
            }
        }
    }

    /// <summary>Startlayout fuer 2560x720: nur Widgets, die ohne Konto und ohne Zusatzgeraet sofort etwas zeigen.</summary>
    private static JsonObject Defaults() => Normalize((JsonObject)JsonNode.Parse("""
    {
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
        { "id": "clock-1",   "type": "clock",   "x": 0,    "y": 0, "w": 760,  "h": 720 },
        { "id": "weather-1", "type": "weather", "x": 760,  "y": 0, "w": 1040, "h": 720 },
        { "id": "sysmon-1",  "type": "sysmon",  "x": 1800, "y": 0, "w": 760,  "h": 720 }
      ]
    }
    """)!);
}
