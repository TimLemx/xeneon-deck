using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using XeneonDeck.Web;

namespace XeneonDeck.Widgets;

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
    public const int ApiVersion = 2;

    /// <summary>Gemeinsamer Teil der Widget-Hostnamen. Muss zu WIDGET_DOMAIN in web/shell/index.html passen.</summary>
    public const string Domain = "widgets.xeneon.example";

    public static string BundledDir => Path.Combine(WebHost.WebRoot, "widgets");
    /// <summary>Eigene Widgets des Nutzers. Einstellbar fuer Tests.</summary>
    public static string UserDir { get; set; } = Path.Combine(AppPaths.ConfigDir, "widgets");

    public static string OriginOf(string type) => $"https://{type}.{Domain}";

    /// <summary>Gueltiger Widget-Typ = Ordnername = DNS-Label: Kleinbuchstaben, Ziffern, "-" (nicht am Rand).</summary>
    public static bool IsValidType(string name) => TypePattern().IsMatch(name);

    [GeneratedRegex("^[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?$")]
    private static partial Regex TypePattern();

    // ---------------------------------------------------------------- Katalog

    /// <summary>Ein Widget-Ordner, der nicht geladen wurde, mit Grund fuer den Nutzer.</summary>
    internal sealed record Problem(string Folder, string Reason, bool User);

    internal sealed record Snapshot(
        JsonObject Manifests,
        IReadOnlyDictionary<string, string> Folders,
        IReadOnlySet<string> UserTypes,
        IReadOnlyList<Problem> Problems);

    private static Snapshot? _current;

    /// <summary>
    /// Alle Manifeste, Schluessel = Widget-Typ. Zwischengespeichert bis <see cref="Invalidate"/>.
    /// Nur lesen – wer sie in eine Nachricht haengt, braucht DeepClone().
    /// </summary>
    public static JsonObject Manifests => Current.Manifests;

    public static string? FolderOf(string type) => Current.Folders.GetValueOrDefault(type);

    /// <summary>Widget-Typen aus dem Ordner fuer eigene Widgets.</summary>
    public static IReadOnlySet<string> UserTypes => Current.UserTypes;

    /// <summary>Widget-Ordner, die nicht geladen wurden (fuer die Einstellungen).</summary>
    public static IReadOnlyList<Problem> Problems => Current.Problems;

    /// <summary>Gibt es den Typ als mitgeliefertes Widget? (Eigene Widgets duerfen ihn nicht belegen.)</summary>
    public static bool IsBundled(string type) =>
        IsValidType(type) && File.Exists(Path.Combine(BundledDir, type, "widget.json"));

    public static void Invalidate() => _current = null;

    /// <summary>Geheime Einstellungen laut Manifest: "secret": true oder Typ "spotify" (enthaelt Secret und Token).</summary>
    public static IReadOnlyCollection<string> SecretKeysOf(JsonNode? manifest)
    {
        if (manifest?["properties"] is not JsonArray props) return [];
        return props.OfType<JsonObject>()
            .Where(p => p["secret"].Bool() || p["type"].Str() == "spotify")
            .Select(p => p["key"].Str())
            .OfType<string>()
            .ToList();
    }

    private static Snapshot Current => _current ??= Scan(BundledDir, UserDir);

    /// <summary>
    /// Liest die Widget-Ordner. Bei gleichem Typ gewinnt das mitgelieferte Widget (sonst koennte ein
    /// eigenes Widget einen mitgelieferten Typ ersetzen und z. B. die Twitch-Anmeldung bekommen).
    /// Alles, was nicht geladen wird, landet mit Grund in <see cref="Snapshot.Problems"/> und im Log.
    /// </summary>
    internal static Snapshot Scan(string bundled, string? user = null)
    {
        var manifests = new JsonObject();
        var folders = new Dictionary<string, string>();
        var userTypes = new HashSet<string>();
        var problems = new List<Problem>();

        void Skip(string folder, string reason, bool isUser)
        {
            problems.Add(new Problem(folder, reason, isUser));
            Log.Write($"Widget {folder} nicht geladen: {reason}");
        }

        foreach (var (root, isUser) in new[] { (bundled, false), (user, true) })
        {
            if (root == null || !Directory.Exists(root)) continue;
            string[] subs;
            try { subs = Directory.GetDirectories(root); }
            catch (Exception ex) { Log.Write($"Widget-Ordner {root} nicht lesbar: {ex.Message}"); continue; }

            foreach (var sub in subs.Order(StringComparer.Ordinal))
            {
                var type = Path.GetFileName(sub);
                // "_" oder "." am Anfang = abgeschaltet (z. B. "_meinwidget" zum Ausprobieren)
                if (type.StartsWith('_') || type.StartsWith('.')) continue;
                var file = Path.Combine(sub, "widget.json");
                if (!File.Exists(file))
                {
                    // Haeufiger Fehler beim Entpacken: Ordner im Ordner
                    var nested = SafeDirs(sub).FirstOrDefault(d => File.Exists(Path.Combine(d, "widget.json")));
                    Skip(sub, nested != null
                        ? $"widget.json liegt eine Ebene zu tief (in „{Path.GetFileName(nested)}“). Diesen Unterordner direkt in den Widget-Ordner legen."
                        : "Keine widget.json im Ordner.", isUser);
                    continue;
                }
                if (!IsValidType(type))
                {
                    Skip(sub, $"Ordnername „{type}“ ist ungültig: nur Kleinbuchstaben, Ziffern und „-“ (nicht am Anfang oder Ende).", isUser);
                    continue;
                }
                if (folders.ContainsKey(type))
                {
                    Skip(sub, $"Den Typ „{type}“ gibt es schon als mitgeliefertes Widget. Ordner umbenennen.", isUser);
                    continue;
                }
                if (!File.Exists(Path.Combine(sub, "index.html")))
                {
                    Skip(sub, "index.html fehlt.", isUser);
                    continue;
                }
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(file)) is not JsonObject m)
                    {
                        Skip(sub, "widget.json enthält kein JSON-Objekt.", isUser);
                        continue;
                    }
                    var api = m["api"].Int(1);
                    if (api > ApiVersion)
                    {
                        Skip(sub, $"Braucht Widget-API {api}, diese Version von Xeneon Deck kann {ApiVersion}. Xeneon Deck aktualisieren.", isUser);
                        continue;
                    }
                    manifests[type] = m;
                    folders[type] = sub;
                    if (isUser) userTypes.Add(type);
                }
                catch (Exception ex) { Skip(sub, "widget.json fehlerhaft: " + ex.Message, isUser); }
            }
        }
        return new Snapshot(manifests, folders, userTypes, problems);
    }

    private static string[] SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return []; }
    }

    // ---------------------------------------------------------------- Dateien ausliefern

    /// <summary>
    /// Datei zu einer Anfrage an eine Widget-Origin, oder null (= 404).
    /// &lt;typ&gt;.widgets…: /shared/* aus dem web-Ordner, /widgets/&lt;typ&gt;/* aus dem Ordner dieses Widgets.
    /// </summary>
    internal static string? ResolveFile(Uri uri, string sharedDir, Func<string, string?> folderOf)
    {
        var host = uri.Host.ToLowerInvariant();
        string path;
        try { path = Uri.UnescapeDataString(uri.AbsolutePath); }
        catch { return null; }
        if (path.Contains('\\') || path.Contains('\0')) return null;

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
