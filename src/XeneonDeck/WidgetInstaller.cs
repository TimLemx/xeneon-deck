using System.IO.Compression;
using System.Text.Json.Nodes;

namespace XeneonDeck;

/// <summary>
/// Installiert und entfernt eigene Widgets im Benutzerordner (%APPDATA%\XeneonDeck\widgets).
/// Eine ZIP-Datei enthaelt das Widget entweder direkt (widget.json in der Wurzel; Typ = Dateiname der ZIP)
/// oder in genau einem Ordner (Typ = Ordnername). Ein vorhandenes eigenes Widget gleichen Typs wird ersetzt.
/// </summary>
internal static class WidgetInstaller
{
    public const long MaxUnpackedBytes = 100L * 1024 * 1024;
    public const int MaxEntries = 5000;

    internal sealed record Result(bool Ok, string Message, string? Type = null, bool Updated = false);

    /// <param name="isBundled">Gibt es den Typ als mitgeliefertes Widget? Dann wird nichts installiert.</param>
    public static Result InstallZip(string zipPath, string userDir, Func<string, bool> isBundled)
    {
        string? temp = null;
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            var files = zip.Entries.Where(e => !e.FullName.EndsWith('/') && !e.FullName.EndsWith('\\')).ToList();
            if (files.Count > MaxEntries) return Fail($"Die ZIP enthält mehr als {MaxEntries} Dateien.");
            if (files.Sum(e => e.Length) > MaxUnpackedBytes) return Fail("Die ZIP ist entpackt größer als 100 MB.");

            // widget.json in der Wurzel oder in genau einem Ordner darunter
            var manifests = files.Where(e => Name(e) is var n && (n == "widget.json" || n.Count(c => c == '/') == 1 && n.EndsWith("/widget.json"))).ToList();
            if (manifests.Count == 0) return Fail("In der ZIP gibt es keine widget.json (weder ganz oben noch in einem Ordner).");
            if (manifests.Count > 1) return Fail("Die ZIP enthält mehrere Widgets. Bitte jedes Widget einzeln als ZIP installieren.");
            var prefix = Name(manifests[0])[..^"widget.json".Length];   // "" oder "ordner/"
            var type = prefix.Length > 0 ? prefix.TrimEnd('/') : TypeFromFileName(zipPath);

            if (!WidgetCatalog.IsValidType(type))
                return Fail($"„{type}“ ist kein gültiger Widget-Name: nur Kleinbuchstaben, Ziffern und „-“ (nicht am Anfang oder Ende). " +
                            (prefix.Length > 0 ? "Den Ordner in der ZIP umbenennen." : "Die ZIP-Datei umbenennen."));
            if (isBundled(type)) return Fail($"„{type}“ gibt es schon als mitgeliefertes Widget. Das Widget unter anderem Namen weitergeben.");

            string name;
            using (var reader = new StreamReader(manifests[0].Open()))
            {
                if (JsonNode.Parse(reader.ReadToEnd()) is not JsonObject m) return Fail("widget.json enthält kein JSON-Objekt.");
                name = m["name"] is JsonValue nv && nv.TryGetValue<string>(out var n) && n.Length > 0 ? n : type;
            }
            if (!files.Any(e => Name(e) == prefix + "index.html")) return Fail("index.html fehlt neben der widget.json.");

            // Erst in einen versteckten Ordner entpacken (wird beim Einlesen ignoriert), dann austauschen
            Directory.CreateDirectory(userDir);
            temp = Path.Combine(userDir, ".install-" + Guid.NewGuid().ToString("N"));
            var tempRoot = Path.GetFullPath(temp) + Path.DirectorySeparatorChar;
            foreach (var entry in files)
            {
                var rel = Name(entry);
                if (!rel.StartsWith(prefix, StringComparison.Ordinal)) continue;   // Dateien neben dem Widget-Ordner
                rel = rel[prefix.Length..];
                var full = Path.GetFullPath(Path.Combine(temp, rel));
                if (!full.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase))
                    return Fail("Die ZIP enthält ungültige Pfade und wurde nicht installiert.");
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                entry.ExtractToFile(full, overwrite: false);
            }

            var target = Path.Combine(userDir, type);
            var updated = Directory.Exists(target);
            if (updated) Directory.Delete(target, recursive: true);
            Directory.Move(temp, target);
            temp = null;
            Log.Write($"Widget {(updated ? "aktualisiert" : "installiert")}: {type} aus {zipPath}");
            return new Result(true, $"„{name}“ wurde {(updated ? "aktualisiert" : "installiert")}.", type, updated);
        }
        catch (System.Text.Json.JsonException ex)
        {
            return Fail("widget.json ist kein gültiges JSON: " + ex.Message);
        }
        catch (InvalidDataException)
        {
            return Fail("Die Datei ist keine gültige ZIP-Datei.");
        }
        catch (Exception ex)
        {
            Log.Write($"Widget aus {zipPath} nicht installiert: {ex}");
            return Fail("Installation fehlgeschlagen: " + ex.Message);
        }
        finally
        {
            if (temp != null) try { Directory.Delete(temp, recursive: true); } catch { }
        }
    }

    /// <summary>Loescht ein eigenes Widget. Mitgelieferte Widgets lassen sich so nicht entfernen.</summary>
    public static Result Remove(string type, string userDir)
    {
        if (!WidgetCatalog.IsValidType(type)) return Fail("Ungültiger Widget-Name.");
        var dir = Path.Combine(userDir, type);
        if (!Directory.Exists(dir)) return Fail($"Das eigene Widget „{type}“ gibt es nicht.");
        try
        {
            Directory.Delete(dir, recursive: true);
            Log.Write("Widget entfernt: " + type);
            return new Result(true, $"„{type}“ wurde entfernt.", type);
        }
        catch (Exception ex)
        {
            Log.Write($"Widget {type} nicht entfernt: {ex.Message}");
            return Fail("Entfernen fehlgeschlagen: " + ex.Message + " (Ist eine Datei des Widgets noch geöffnet?)");
        }
    }

    /// <summary>
    /// Typ aus dem Dateinamen einer ZIP ohne Ordner: "Mein Widget (1).zip" -> "mein-widget"
    /// (Browser haengen bei wiederholtem Download " (1)" an).
    /// </summary>
    internal static string TypeFromFileName(string zipPath)
    {
        var name = Path.GetFileNameWithoutExtension(zipPath).ToLowerInvariant();
        name = System.Text.RegularExpressions.Regex.Replace(name, @"\s*\(\d+\)$", "");
        name = System.Text.RegularExpressions.Regex.Replace(name, "[^a-z0-9]+", "-").Trim('-');
        return name;
    }

    /// <summary>Pfad in der ZIP mit "/" als Trenner (manche Packer schreiben "\").</summary>
    private static string Name(ZipArchiveEntry e) => e.FullName.Replace('\\', '/');

    private static Result Fail(string message) => new(false, message);
}
