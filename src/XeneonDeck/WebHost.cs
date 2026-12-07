using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace XeneonDeck;

/// <summary>Gemeinsame WebView2-Umgebung fuer Edge-Fenster und Einstellungen.</summary>
internal static class WebHost
{
    /// <summary>Virtueller Hostname, unter dem der web-Ordner erreichbar ist.</summary>
    public const string Host = "deck.xeneon.example";
    public const string Origin = "https://" + Host;

    /// <summary>Vom Host selbst beantwortete Adressen (z. B. das Hintergrundbild).</summary>
    public const string HostOrigin = "https://host.xeneon.example";

    private static Task<CoreWebView2Environment>? _env;

    public static string WebRoot { get; set; } = "";

    public static Task<CoreWebView2Environment> Environment => _env ??= CreateEnv();

    private static Task<CoreWebView2Environment> CreateEnv()
    {
        Directory.CreateDirectory(AppPaths.WebViewData);
        var options = new CoreWebView2EnvironmentOptions
        {
            // Videos und Audio duerfen ohne vorheriges Tippen starten.
            AdditionalBrowserArguments = "--autoplay-policy=no-user-gesture-required",
            // Eigene Browser-Erweiterungen (z. B. Werbeblocker) aus %APPDATA%\XeneonDeck\extensions
            AreBrowserExtensionsEnabled = true,
        };
        return CoreWebView2Environment.CreateAsync(null, AppPaths.WebViewData, options);
    }

    /// <summary>Richtet ein WebView2-Steuerelement ein und laedt die angegebene Seite.</summary>
    public static async Task InitAsync(WebView2 view, string page, bool locked, Action<JsonObject> onMessage)
    {
        var env = await Environment;
        await view.EnsureCoreWebView2Async(env);
        var core = view.CoreWebView2;
        await LoadExtensions(core.Profile);

        core.SetVirtualHostNameToFolderMapping(Host, WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        // Nachrichten aus iframes (chrome.webview in Frames) werden bewusst nicht abonniert:
        // nur die oberste Seite (Shell bzw. Einstellungen) spricht mit dem Host.

        // Widgets: je Typ eine eigene Origin, Dateien aus web/widgets oder dem Benutzerordner (WidgetCatalog).
        core.AddWebResourceRequestedFilter("https://*." + WidgetCatalog.Domain + "/*", CoreWebView2WebResourceContext.All);
        core.AddWebResourceRequestedFilter("https://" + WidgetCatalog.LegacyHost + "/*", CoreWebView2WebResourceContext.All);
        // Hintergrundbild direkt aus Windows ausliefern (liegt ausserhalb des web-Ordners).
        core.AddWebResourceRequestedFilter(HostOrigin + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) =>
        {
            try
            {
                var uri = new Uri(e.Request.Uri);
                if (uri.Host.EndsWith(WidgetCatalog.Domain, StringComparison.OrdinalIgnoreCase))
                {
                    e.Response = WidgetResponse(env, uri);
                    return;
                }
                if (uri.AbsolutePath == "/wallpaper" && WallpaperService.CurrentFile is { } file && File.Exists(file))
                {
                    var bytes = File.ReadAllBytes(file);
                    e.Response = env.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
                        $"Content-Type: {WallpaperService.ContentType(file)}\r\nCache-Control: max-age=31536000");
                    return;
                }
            }
            catch (Exception ex)
            {
                Log.Write($"Datei {e.Request.Uri} konnte nicht ausgeliefert werden: {ex.Message}");
            }
            e.Response = env.CreateWebResourceResponse(null, 404, "Not Found", "");
        };

        // Eingebettete Player (Twitch) brauchen ihre Login-Cookies auch im iframe
        core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;

        var s = core.Settings;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = !locked;
        s.IsPinchZoomEnabled = !locked;
        s.IsSwipeNavigationEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = !locked;
        s.AreDefaultContextMenusEnabled = !locked || TrayApp.DevMode;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;

        // Links mit target=_blank im Standardbrowser oeffnen statt in einem WebView-Fenster.
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            OpenExternal(e.Uri);
        };

        // Navigation weg von der eigenen Seite verhindern (Widgets laufen in iframes).
        core.NavigationStarting += (_, e) =>
        {
            if (!e.Uri.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase))
            {
                e.Cancel = true;
                OpenExternal(e.Uri);
            }
        };

        core.WebMessageReceived += (_, e) =>
        {
            // Nur von Shell bzw. Einstellungen (nie von Widgets oder fremden Seiten)
            if (!e.Source.StartsWith(Origin + "/", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (JsonNode.Parse(e.WebMessageAsJson) is JsonObject msg) onMessage(msg);
            }
            catch (Exception ex)
            {
                Log.Write("Nachricht aus der Oberflaeche fehlerhaft: " + ex.Message);
            }
        };

        core.ProcessFailed += (_, e) =>
        {
            Log.Write($"WebView2-Prozess abgestuerzt: {e.ProcessFailedKind}");
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.RenderProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
            {
                try { core.Reload(); } catch { }
            }
        };

        // Beim Entwickeln nie alte Dateien aus dem Cache laden (Live-Neuladen)
        if (TrayApp.DevMode)
        {
            try { await core.CallDevToolsProtocolMethodAsync("Network.setCacheDisabled", "{\"cacheDisabled\":true}"); }
            catch (Exception ex) { Log.Write("Cache konnte nicht abgeschaltet werden: " + ex.Message); }
        }

        core.Navigate($"{Origin}/{page}");
    }

    /// <summary>Antwort fuer eine Widget-Origin: Datei aus dem Widget- bzw. shared-Ordner, sonst 404.</summary>
    internal static CoreWebView2WebResourceResponse WidgetResponse(CoreWebView2Environment env, Uri uri)
    {
        var file = WidgetCatalog.ResolveFile(uri, Path.Combine(WebRoot, "shared"), WidgetCatalog.FolderOf);
        if (file == null) return env.CreateWebResourceResponse(null, 404, "Not Found", "");
        // Ganz einlesen: haelt keine Datei offen, die gerade bearbeitet wird (Live-Neuladen)
        var bytes = File.ReadAllBytes(file);
        return env.CreateWebResourceResponse(new MemoryStream(bytes), 200, "OK",
            $"Content-Type: {WidgetCatalog.ContentType(file)}\r\nCache-Control: no-cache");
    }

    public static string ExtensionsDir => Path.Combine(AppPaths.ConfigDir, "extensions");
    private static Task? _extensions;

    /// <summary>
    /// Laedt entpackte Erweiterungen (je ein Unterordner mit manifest.json) einmalig ins gemeinsame Profil.
    /// Neue oder geaenderte Erweiterungen werden beim naechsten Start uebernommen.
    /// </summary>
    public static Task LoadExtensions(CoreWebView2Profile profile) => _extensions ??= DoLoadExtensions(profile);

    /// <summary>Eigene Erweiterungen (fuer die Einstellungen): Id, Name, Einstellungsseite.</summary>
    public static List<(string Id, string Name, string? Options)> Extensions { get; } = new();

    private static async Task DoLoadExtensions(CoreWebView2Profile profile)
    {
        // Ordner -> (Id, Stand der manifest.json). Unveraenderte Erweiterungen NICHT neu installieren:
        // eine Neuinstallation setzt ihre Einstellungen zurueck (uBlock Lite verliert z. B. seinen Filtermodus).
        var stateFile = Path.Combine(AppPaths.DataDir, "extensions.json");
        var state = new Dictionary<string, string[]>();
        try
        {
            if (File.Exists(stateFile))
                state = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string[]>>(File.ReadAllText(stateFile)) ?? new();
        }
        catch { }

        List<CoreWebView2BrowserExtension> installed = new();
        try { installed = (await profile.GetBrowserExtensionsAsync()).ToList(); } catch { /* keine installiert */ }

        var next = new Dictionary<string, string[]>();
        try
        {
            Directory.CreateDirectory(ExtensionsDir);
            foreach (var dir in Directory.GetDirectories(ExtensionsDir))
            {
                var manifest = Path.Combine(dir, "manifest.json");
                if (!File.Exists(manifest)) continue;
                var key = Path.GetFileName(dir).ToLowerInvariant();
                var stamp = File.GetLastWriteTimeUtc(manifest).Ticks.ToString();
                try
                {
                    var known = state.TryGetValue(key, out var st) ? installed.FirstOrDefault(e => e.Id == st[0]) : null;
                    CoreWebView2BrowserExtension ext;
                    if (known != null && st![1] == stamp)
                    {
                        ext = known;
                        if (!ext.IsEnabled) await ext.EnableAsync(true);
                    }
                    else
                    {
                        if (known != null) await known.RemoveAsync();       // Update: alte Version weg
                        ext = await profile.AddBrowserExtensionAsync(dir);
                        Log.Write($"Erweiterung installiert: {ext.Name}");
                    }
                    next[key] = [ext.Id, stamp];
                    string? options = null;
                    try
                    {
                        var m = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest));
                        options = m?["options_page"]?.GetValue<string>() ?? m?["options_ui"]?["page"]?.GetValue<string>();
                    }
                    catch { }
                    Extensions.Add((ext.Id, ext.Name, options));
                }
                catch (Exception ex)
                {
                    Log.Write($"Erweiterung {Path.GetFileName(dir)} nicht geladen: {ex.Message}");
                }
            }

            // Selbst installierte Erweiterungen entfernen, deren Ordner geloescht wurde
            // (eingebaute Microsoft-Erweiterungen bleiben unangetastet).
            var keep = next.Values.Select(v => v[0]).ToHashSet();
            foreach (var old in state.Values.Select(v => v[0]).Where(id => !keep.Contains(id)))
            {
                var ext = installed.FirstOrDefault(e => e.Id == old);
                if (ext != null) { Log.Write($"Erweiterung entfernt: {ext.Name}"); await ext.RemoveAsync(); }
            }

            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(stateFile, System.Text.Json.JsonSerializer.Serialize(next));
            if (Extensions.Count > 0) Log.Write("Erweiterungen aktiv: " + string.Join(", ", Extensions.Select(e => e.Name)));
        }
        catch (Exception ex)
        {
            Log.Write("Erweiterungen: " + ex.Message);
        }
    }

    public static void Post(WebView2? view, JsonObject msg)
    {
        try
        {
            view?.CoreWebView2?.PostWebMessageAsJson(msg.ToJsonString());
        }
        catch (Exception ex)
        {
            Log.Write("Nachricht an die Oberflaeche fehlgeschlagen: " + ex.Message);
        }
    }

    public static void OpenExternal(string uri)
    {
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u) || (u.Scheme != "https" && u.Scheme != "http")) return;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Write("Link konnte nicht geoeffnet werden: " + ex.Message);
        }
    }
}
