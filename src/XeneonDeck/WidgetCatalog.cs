using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XeneonDeck;

/// <summary>
/// Kennt alle installierten Widgets und liefert ihre Dateien aus.
///
/// Widgets kommen aus zwei Ordnern: den mitgelieferten (web/widgets) und den eigenen des Nutzers
/// (%APPDATA%\XeneonDeck\widgets). Jeder Widget-Typ laeuft auf seiner eigenen Origin
/// https://&lt;typ&gt;.widgets.xeneon.example und hat damit eigenen localStorage; ein Widget kommt weder an
/// die Daten eines anderen Typs noch an Shell oder Host. Unter seiner Origin sind nur /shared/* und
/// /widgets/&lt;typ&gt;/* erreichbar, nie die Dateien eines anderen Widgets.
/// </summary>
internal static partial class WidgetCatalog
{
    /// <summary>
    /// Version der Widget-API (deck.js, Nachrichten, Manifest). Muss zu Deck.version in web/shared/deck.js passen.
    /// Erhoehen, wenn Widgets etwas Neues voraussetzen koennen; Widgets geben im Manifest "api" an, was sie brauchen.
    /// </summary>
    public const int ApiVersion = 1;

    /// <summary>Gemeinsamer Teil der Widget-Hostnamen. Muss zu WIDGET_DOMAIN in web/shell/index.html passen.</summary>
    public const string Domain = "widgets.xeneon.example";

    /// <summary>Fruehere gemeinsame Origin aller Widgets; liefert nur noch die Umzugsseite aus.</summary>
    public const string LegacyHost = Domain;

    public static string BundledDir => Path.Combine(WebHost.WebRoot, "widgets");
    /// <summary>Eigene Widgets des Nutzers. Einstellbar fuer Tests.</summary>
    public static string UserDir { get; set; } = Path.Combine(AppPaths.ConfigDir, "widgets");

    public static string OriginOf(string type) => $"https://{type}.{Domain}";

    /// <summary>Gueltiger Widget-Typ = Ordnername = DNS-Label: Kleinbuchstaben, Ziffern, "-" (nicht am Rand).</summary>
    public static bool IsValidType(string name) => TypePattern().IsMatch(name);

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex TypePattern();

    // ---------------------------------------------------------------- Katalog

    internal sealed record Snapshot(JsonObject Manifests, IReadOnlyDictionary<string, string> Folders);

    private static Snapshot? _current;

    /// <summary>
    /// Alle Manifeste, Schluessel = Widget-Typ. Zwischengespeichert bis <see cref="Invalidate"/>.
    /// Nur lesen – wer sie in eine Nachricht haengt, braucht DeepClone().
    /// </summary>
    public static JsonObject Manifests => Current.Manifests;

    public static string? FolderOf(string type) => Current.Folders.GetValueOrDefault(type);

    public static void Invalidate() => _current = null;

    private static Snapshot Current => _current ??= Scan(BundledDir, UserDir);

    /// <summary>
    /// Liest die Widget-Ordner. Bei gleichem Typ gewinnt der erste Ordner (mitgelieferte Widgets lassen sich
    /// nicht durch eigene ersetzen, sonst bekaeme ein fremdes Widget z. B. die Twitch-Anmeldung).
    /// </summary>
    internal static Snapshot Scan(params string[] roots)
    {
        var manifests = new JsonObject();
        var folders = new Dictionary<string, string>();
        foreach (var root in roots)
        {
            if (!Directory.Exists(root)) continue;
            string[] subs;
            try { subs = Directory.GetDirectories(root); }
            catch (Exception ex) { Log.Write($"Widget-Ordner {root} nicht lesbar: {ex.Message}"); continue; }

            foreach (var sub in subs.Order(StringComparer.Ordinal))
            {
                var type = Path.GetFileName(sub);
                // "_" oder "." am Anfang = abgeschaltet (z. B. "_meinwidget" zum Ausprobieren)
                if (type.StartsWith('_') || type.StartsWith('.')) continue;
                var file = Path.Combine(sub, "widget.json");
                if (!File.Exists(file)) continue;
                if (!IsValidType(type))
                {
                    Log.Write($"Widget {sub} ignoriert: Ordnername nur aus Kleinbuchstaben, Ziffern und \"-\".");
                    continue;
                }
                if (folders.TryGetValue(type, out var existing))
                {
                    Log.Write($"Widget {sub} ignoriert: Typ \"{type}\" gibt es schon ({existing}).");
                    continue;
                }
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject m) continue;
                    var api = m["api"] is JsonValue av && av.TryGetValue<int>(out var a) ? a : 1;
                    if (api > ApiVersion)
                    {
                        Log.Write($"Widget {type} braucht Widget-API {api}, diese Version kann {ApiVersion}. Xeneon Deck aktualisieren.");
                        continue;
                    }
                    manifests[type] = m;
                    folders[type] = sub;
                }
                catch (Exception ex) { Log.Write($"widget.json in {sub} fehlerhaft: {ex.Message}"); }
            }
        }
        return new Snapshot(manifests, folders);
    }

    // ---------------------------------------------------------------- Dateien ausliefern

    /// <summary>
    /// Datei zu einer Anfrage an eine Widget-Origin, oder null (= 404).
    /// &lt;typ&gt;.widgets…: /shared/* aus dem web-Ordner, /widgets/&lt;typ&gt;/* aus dem Ordner dieses Widgets.
    /// widgets… (alte gemeinsame Origin): nur /shared/migrate.html.
    /// </summary>
    internal static string? ResolveFile(Uri uri, string sharedDir, Func<string, string?> folderOf)
    {
        var host = uri.Host.ToLowerInvariant();
        string path;
        try { path = Uri.UnescapeDataString(uri.AbsolutePath); }
        catch { return null; }
        if (path.Contains('\\') || path.Contains('\0')) return null;

        if (host == LegacyHost)
            return path == "/shared/migrate.html" ? Inside(sharedDir, "migrate.html") : null;

        if (!host.EndsWith("." + Domain, StringComparison.Ordinal)) return null;
        var type = host[..^(Domain.Length + 1)];
        if (!IsValidType(type)) return null;

        if (path.StartsWith("/shared/", StringComparison.Ordinal))
            return Inside(sharedDir, path["/shared/".Length..]);

        var prefix = "/widgets/" + type + "/";
        if (path.StartsWith(prefix, StringComparison.Ordinal) && folderOf(type) is { } folder)
            return Inside(folder, path[prefix.Length..]);
        return null;
    }

    /// <summary>Pfad unterhalb von root, oder null bei Ausbruchsversuch (.., absolute Pfade) oder fehlender Datei.</summary>
    private static string? Inside(string root, string relative)
    {
        if (relative.Length == 0) return null;
        try
        {
            var full = Path.GetFullPath(Path.Combine(root, relative));
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(full) ? full : null;
        }
        catch
        {
            return null;
        }
    }

    public static string ContentType(string file) => Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".html" or ".htm" => "text/html; charset=utf-8",
        ".js" or ".mjs" => "text/javascript; charset=utf-8",
        ".css" => "text/css; charset=utf-8",
        ".json" => "application/json; charset=utf-8",
        ".svg" => "image/svg+xml",
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".ico" => "image/x-icon",
        ".woff2" => "font/woff2",
        ".woff" => "font/woff",
        ".ttf" => "font/ttf",
        ".mp3" => "audio/mpeg",
        ".ogg" => "audio/ogg",
        ".wav" => "audio/wav",
        ".mp4" => "video/mp4",
        ".webm" => "video/webm",
        ".txt" => "text/plain; charset=utf-8",
        _ => "application/octet-stream",
    };
}
