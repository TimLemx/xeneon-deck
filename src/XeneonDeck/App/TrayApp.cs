using System.Text.Json.Nodes;
using Microsoft.Win32;
using XeneonDeck.Config;
using XeneonDeck.Edge;
using XeneonDeck.Integrations;
using XeneonDeck.Update;
using XeneonDeck.Web;
using XeneonDeck.Widgets;

namespace XeneonDeck.App;

/// <summary>
/// Mittelpunkt der App: Tray-Symbol und -Menue, Einstellungsfenster, Nachrichten von Shell und Einstellungen,
/// eigene Widgets. Bildschirm und Eingaben am Edge: <see cref="EdgeDisplay"/>; Zustands-Nachrichten:
/// <see cref="HostState"/>; Host-Funktionen der Widgets: die Integrationen (kennt keine einzelne davon).
/// </summary>
internal sealed class TrayApp : ApplicationContext, IHostContext
{
    private readonly SynchronizationContext _ui;
    private readonly ConfigStore _config = new();
    private readonly Icon _icon, _trayIcon;
    private readonly NotifyIcon _tray;
    private readonly EdgeDisplay _display;
    private readonly IReadOnlyList<IHostIntegration> _integrations;
    private readonly HostState _state;
    private readonly UpdateService _update;
    private readonly System.Windows.Forms.Timer _nativeTimer;
    private readonly FolderWatcher? _webWatcher;
    private readonly FolderWatcher? _userWidgetWatcher;
    private SettingsWindow? _settings;
    private WebLoginWindow? _webLogin;
    private bool _warnedMissing;

    /// <param name="updatedTo">Version, auf die gerade aktualisiert wurde (Meldung im Tray), sonst null.</param>
    public TrayApp(EventWaitHandle showSettingsSignal, string? updatedTo = null)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        var (webRoot, isSource) = AppPaths.ResolveWebRoot();
        WebHost.WebRoot = webRoot;
        AppStatus.DevMode = isSource;
        Log.Write($"Start. Web-Ordner: {webRoot}{(isSource ? " (Quellordner, Live-Neuladen aktiv)" : "")}");
        if (!isSource) SystemTweaks.ClaimAutostart();

        _config.SecretKeysOf = type => WidgetCatalog.SecretKeysOf(WidgetCatalog.Manifests[type]);
        _config.Load();
        _icon = AppIcon.Create();
        _trayIcon = AppIcon.Small(_icon);
        _tray = CreateTray();

        _display = new EdgeDisplay(_config);
        _display.Window.MessageReceived += msg => HandleMessage(msg, fromSettings: false);
        _display.MouseToggleRequested += ToggleMouseBlock;
        _display.WallpaperChanged += PushToEdge;

        _integrations = HostIntegrations.Create(this);
        _display.Attach(_integrations);
        _update = new UpdateService(_config, _ui);
        _update.Changed += () => _settings?.Post(new JsonObject { ["type"] = "update", ["update"] = _update.Status() });
        _update.Restarting += ExitApp;
        _state = new HostState(_config, _display, _integrations, _update);
        // Discord meldet beim Sprechen sehr haeufig Aenderungen -> gebuendelt weitergeben
        _nativeTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _nativeTimer.Tick += (_, _) => { _nativeTimer.Stop(); PushNative(); };
        foreach (var integration in _integrations)
            integration.Changed += () => { if (!_nativeTimer.Enabled) _nativeTimer.Start(); };

        ApplyPlacement();
        if (_display.Screen == null) ShowSettings();
        if (updatedTo != null)
            _tray.ShowBalloonTip(5000, "Xeneon Deck", $"Auf Version {updatedTo} aktualisiert.", ToolTipIcon.Info);

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        // Beim Entwickeln: Aenderungen im web-Ordner laden Edge (und bei Bedarf die Einstellungen) neu
        if (isSource) _webWatcher = FolderWatcher.TryCreate(webRoot, 350, _ui, OnWebFolderChanged);
        // Eigene Widgets immer beobachten: ein hineinkopiertes Widget erscheint ohne Neustart unter "+ Widget"
        _userWidgetWatcher = FolderWatcher.TryCreate(WidgetCatalog.UserDir, 500, _ui, OnUserWidgetsChanged);

        // Zweiter Start der EXE -> Einstellungen dieses Prozesses oeffnen.
        ThreadPool.RegisterWaitForSingleObject(showSettingsSignal,
            (_, _) => _ui.Post(_ => ShowSettings(), null), null, Timeout.Infinite, false);
    }

    private NotifyIcon CreateTray()
    {
        var mouseItem = new ToolStripMenuItem("Maus auf dem Edge sperren", null, (_, _) => ToggleMouseBlock());
        var menu = new ContextMenuStrip();
        menu.Items.Add("Einstellungen…", null, (_, _) => ShowSettings());
        menu.Items.Add(mouseItem);
        menu.Items.Add("Edge neu laden", null, (_, _) => _display.Window.Reload());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Entwicklertools (Edge)", null, (_, _) => _display.Window.OpenDevTools());
        menu.Items.Add("Log-Datei öffnen", null, (_, _) => OpenLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => ExitApp());
        menu.Opening += (_, _) => mouseItem.Checked = _config.BlockMouse;

        var tray = new NotifyIcon { Icon = _trayIcon, Text = "Xeneon Deck", ContextMenuStrip = menu, Visible = true };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        return tray;
    }

    // ---------------------------------------------------------------- Bildschirm und Zustand

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        _ui.Post(_ => { ApplyPlacement(); PushStatusToSettings(); }, null);

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General)
            _ui.Post(_ => _display.RefreshWallpaper(), null);
    }

    private void ApplyPlacement()
    {
        _display.Apply();
        if (_display.Screen != null) _warnedMissing = false;
        else if (!_warnedMissing)
        {
            _warnedMissing = true;
            _tray.ShowBalloonTip(5000, "Xeneon Deck", "Xeneon Edge nicht gefunden. Bildschirm in den Einstellungen wählen.", ToolTipIcon.Warning);
        }
        PushToEdge();
    }

    private void PushToEdge() => _display.Window.Post(_state.ForEdge());
    private void PushStateToSettings() => _settings?.Post(_state.ForSettings());
    private void PushStatusToSettings() => _settings?.Post(_state.StatusForSettings());

    private void PushNative()
    {
        _display.Window.Post(new JsonObject { ["type"] = "native", ["native"] = _state.Native(forSettings: false) });
        _settings?.Post(new JsonObject { ["type"] = "native", ["native"] = _state.Native(forSettings: true) });
    }

    // ---------------------------------------------------------------- Nachrichten

    private void HandleMessage(JsonObject msg, bool fromSettings)
    {
        var type = msg["type"].Str();
        try
        {
            if (fromSettings ? !HandleSettingsMessage(type, msg) : !HandleEdgeMessage(type, msg))
                Log.Write($"Unbekannte Nachricht {(fromSettings ? "der Einstellungen" : "der Shell")}: {type}");
        }
        catch (Exception ex)
        {
            Log.Write($"Nachricht '{type}' fehlgeschlagen: {ex}");
        }
    }

    /// <summary>Nachrichten der Shell auf dem Edge. False, wenn unbekannt.</summary>
    private bool HandleEdgeMessage(string? type, JsonObject msg)
    {
        switch (type)
        {
            case "ready":
                // Neu geladene Seite: Manifeste frisch einlesen (neue/geaenderte Widgets ohne Neustart)
                WidgetCatalog.Invalidate();
                PushToEdge();
                return true;
            case "page":
                _display.ShowPage(msg["index"].Int(), msg["overview"].Bool());
                return true;
            case "widgetRequest" when msg["request"] is JsonObject req && msg["widgetId"].Str() is { } widgetId:
                HandleWidgetRequest(widgetId, req);
                return true;
            case "browser" when msg["widgetId"].Str() is { } browserId:
            {
                // Browser-Widget: Shell meldet Position (Fensterpixel) und Sichtbarkeit
                var rect = msg["rect"].Rect();
                var url = msg["url"].Str() ?? "";
                if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                    !url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) url = "https://m.youtube.com/";
                _display.Window.SetBrowser(browserId, rect, msg["tile"].Rect(), msg["visible"].Bool() && !rect.IsEmpty,
                    msg["radius"].Int(), url, msg["mobile"].Bool(true), Math.Clamp(msg["zoom"].Num(1), 0.5, 3));
                return true;
            }
            case "swipeZones":
                _display.SetSwipeZones(msg["zones"] as JsonArray);
                return true;
            case "tapZones":
                _display.SetTapZones(msg["zones"] as JsonArray);
                return true;
            default:
                return false;
        }
    }

    /// <summary>Nachrichten der Einstellungsseite. Unbekannte gehen an die Integrationen (Anmeldungen usw.).</summary>
    private bool HandleSettingsMessage(string? type, JsonObject msg)
    {
        switch (type)
        {
            case "ready":
                WidgetCatalog.Invalidate();
                PushStateToSettings();
                return true;
            case "saveConfig" when msg["config"] is JsonObject cfg:
                if (!_config.Replace((JsonObject)cfg.DeepClone()))
                {
                    // Der Host hat inzwischen selbst etwas geaendert: Einstellungen bekommen den aktuellen Stand
                    Log.Write("Veraltete Konfiguration der Einstellungen verworfen");
                    PushStateToSettings();
                    return true;
                }
                _display.Window.PruneBrowsers(_config.Widgets.Select(w => w["id"].Str() ?? "").ToHashSet());
                ApplyPlacement();
                PushStatusToSettings();
                return true;
            case "setAutostart":
                SystemTweaks.Autostart = msg["on"].Bool();
                PushStateToSettings();
                return true;
            case "setTaskbarAllDisplays":
                SystemTweaks.TaskbarOnAllDisplays = msg["on"].Bool();
                PushStateToSettings();
                return true;
            case "reloadEdge":
                _display.Window.Reload();
                return true;
            case "devtools":
                if (msg["target"].Str() == "settings") _settings?.OpenDevTools();
                else _display.Window.OpenDevTools();
                return true;
            case "showPage":
                // In den Einstellungen gewaehlte Seite auch auf dem Edge zeigen
                _display.Window.Post(new JsonObject { ["type"] = "showPage", ["index"] = msg["index"].Int() });
                return true;
            case "highlight":
                // In den Einstellungen gewaehlte Kachel auf dem Edge kurz markieren (welche ist welche?)
                if (msg["widgetId"].Str() is { Length: > 0 and < 100 } hid)
                    _display.Window.Post(new JsonObject { ["type"] = "highlight", ["widgetId"] = hid });
                return true;
            case "webLogin":
                OpenWebLogin(msg["url"].Str() ?? "", msg["title"].Str() ?? "Anmelden");
                return true;
            case "openExtension":
            {
                var ext = WebHost.Extensions.FirstOrDefault(e => e.Id == msg["id"].Str());
                if (ext.Id != null && ext.Options != null)
                    OpenWebLogin($"chrome-extension://{ext.Id}/{ext.Options}", ext.Name + " – Einstellungen");
                return true;
            }
            case "openWidgetFolder":
                OpenWidgetFolder();
                return true;
            case "installWidget":
                InstallWidgetFromZip();
                return true;
            case "removeWidget" when msg["widgetType"].Str() is { } removeType:
                WidgetChanged(WidgetInstaller.Remove(removeType, WidgetCatalog.UserDir));
                return true;
            case "updateCheck":
                _ = _update.CheckAsync();
                return true;
            case "updateInstall":
                _ = _update.InstallAsync();
                return true;
            case not null:
                // Anmeldungen usw. der Integrationen (twitchConnect, discordConnect, spotifyConnect ...)
                return _integrations.Any(i => i.HandleSettingsMessage(type, msg));
            default:
                return false;
        }
    }

    /// <summary>
    /// Bitten eines Widgets an den Host: im Widget <c>Deck.request({ type: ..., ... })</c>.
    /// "browser", "swipeZone" und "tapZones" beantwortet schon die Shell, sie kommen hier nicht an.
    /// Alles Widget-spezifische erledigen die Integrationen.
    /// </summary>
    private void HandleWidgetRequest(string widgetId, JsonObject req)
    {
        switch (req["type"].Str())
        {
            case null:
                break;
            case "log" when req["text"].Str() is { } text:
                // Diagnose aus Widgets, gekuerzt
                Log.Write($"Widget {widgetId}: {text[..Math.Min(400, text.Length)]}");
                break;
            case "browserCmd":
                _display.Window.BrowserCommand(widgetId, req["action"].Str() ?? "");
                break;
            case var type:
                if (!_integrations.Any(i => i.HandleWidgetRequest(widgetId, type, req)))
                    Log.Write($"Widget {widgetId}: unbekannte Bitte '{type}'");
                break;
        }
    }

    // ---------------------------------------------------------------- IHostContext (fuer Integrationen)

    SynchronizationContext IHostContext.Ui => _ui;
    void IHostContext.PostToSettings(JsonObject message) => _settings?.Post(message);
    void IHostContext.PushStateToSettings() => PushStateToSettings();
    void IHostContext.ActivateSettings() => _settings?.Activate();

    void IHostContext.MoveTile(string widgetId, Rectangle bounds)
    {
        if (_config.Widgets.FirstOrDefault(w => w["id"].Str() == widgetId) is not { } widget) return;
        _config.Update(_ => { widget["x"] = bounds.X; widget["y"] = bounds.Y; widget["w"] = bounds.Width; widget["h"] = bounds.Height; });
        ApplyPlacement();
        PushStateToSettings();
    }

    void IHostContext.SetWidgetSetting(string widgetId, string key, JsonNode? value)
    {
        if (_config.Widgets.FirstOrDefault(w => w["id"].Str() == widgetId) is not { } widget) return;
        _config.Update(_ => widget["settings"]![key] = value?.DeepClone());
        ApplyPlacement();
        PushStateToSettings();
    }

    /// <summary>Normales Fenster zum Anmelden (Twitch, Google/YouTube) im gemeinsamen WebView2-Profil.</summary>
    public void OpenWebLogin(string url, string title, string? cookieSite = null, string? cookieName = null)
    {
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase)) return;
        _webLogin?.Close();
        _webLogin = new WebLoginWindow(_icon, url, title, cookieSite, cookieName);
        // Nach dem Schliessen Edge neu laden, damit Player/Browser-Widgets die Anmeldung uebernehmen
        _webLogin.FormClosed += (s, _) =>
        {
            if (ReferenceEquals(s, _webLogin)) _webLogin = null;
            _display.Window.PruneBrowsers(Array.Empty<string>());
            _display.Window.Reload();
        };
        _webLogin.Show();
        _webLogin.Activate();
    }

    // ---------------------------------------------------------------- Eigene Widgets

    private static void OpenWidgetFolder()
    {
        try
        {
            Directory.CreateDirectory(WidgetCatalog.UserDir);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(WidgetCatalog.UserDir) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write("Widget-Ordner nicht geoeffnet: " + ex.Message); }
    }

    private void InstallWidgetFromZip()
    {
        using var dialog = new OpenFileDialog
        {
            Title = "Widget installieren",
            Filter = "Widget (*.zip)|*.zip",
            CheckFileExists = true,
        };
        if (dialog.ShowDialog(_settings) != DialogResult.OK) return;
        WidgetChanged(WidgetInstaller.InstallZip(dialog.FileName, WidgetCatalog.UserDir, WidgetCatalog.IsBundled));
    }

    /// <summary>Ergebnis an die Einstellungen; neuer Zustand sofort (der Ordner-Beobachter kommt spaeter auch noch).</summary>
    private void WidgetChanged(WidgetInstaller.Result r)
    {
        if (r.Ok) OnUserWidgetsChanged(r.Type == null ? [] : [Path.Combine(WidgetCatalog.UserDir, r.Type, "widget.json")]);
        _settings?.Post(new JsonObject
        {
            ["type"] = "widgetResult", ["ok"] = r.Ok, ["text"] = r.Message, ["widgetType"] = r.Type, ["updated"] = r.Updated,
        });
    }

    /// <summary>
    /// Eigene Widgets geaendert: Manifeste neu lesen. Das Edge nur neu laden, wenn ein benutztes Widget betroffen ist
    /// (sonst liefen z. B. Videos neu an); die Einstellungen bekommen nur den neuen Zustand.
    /// </summary>
    private void OnUserWidgetsChanged(IReadOnlyCollection<string> paths)
    {
        WidgetCatalog.Invalidate();
        var root = Path.GetFullPath(WidgetCatalog.UserDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var changed = paths
            .Where(p => p.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            .Select(p => p[root.Length..].Split(Path.DirectorySeparatorChar)[0])
            .ToHashSet(StringComparer.Ordinal);
        if (_config.Widgets.Any(w => w["type"].Str() is { } t && changed.Contains(t))) _display.Window.Reload();
        else PushToEdge();
        PushStateToSettings();
    }

    private void OnWebFolderChanged(IReadOnlyCollection<string> paths)
    {
        WidgetCatalog.Invalidate();
        _display.Window.Reload();
        var sep = Path.DirectorySeparatorChar;
        if (paths.Any(p => p.Contains(sep + "settings" + sep) || p.Contains(sep + "shared" + sep)
                           || p.EndsWith("widget.json", StringComparison.OrdinalIgnoreCase)))
            _settings?.Reload();
    }

    // ---------------------------------------------------------------- Aktionen

    private void ShowSettings()
    {
        if (_settings == null || _settings.IsDisposed)
        {
            _settings = new SettingsWindow(_icon);
            _settings.MessageReceived += msg => HandleMessage(msg, fromSettings: true);
            _settings.FormClosed += (_, _) =>
            {
                _settings = null;
                foreach (var i in _integrations) i.SettingsClosed();
            };
            _settings.Show();
        }
        if (_settings.WindowState == FormWindowState.Minimized) _settings.WindowState = FormWindowState.Normal;
        // Sicher nach vorne holen, auch wenn gerade ein anderes Programm den Vordergrund hat.
        _settings.TopMost = true;
        _settings.TopMost = false;
        _settings.Activate();
    }

    private void ToggleMouseBlock()
    {
        _config.Update(root => root["blockMouse"] = !_config.BlockMouse);
        ApplyPlacement();
        PushStateToSettings();
    }

    private static void OpenLog()
    {
        try
        {
            if (!File.Exists(AppPaths.LogFile)) Log.Write("Log angelegt.");
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(AppPaths.LogFile) { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write("Log-Datei nicht geoeffnet: " + ex.Message); }
    }

    private void ExitApp()
    {
        AppStatus.Exiting = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _nativeTimer.Dispose();
        _update.Dispose();
        foreach (var i in _integrations) i.Dispose();
        _webWatcher?.Dispose();
        _userWidgetWatcher?.Dispose();
        _tray.Visible = false;
        _settings?.Close();
        _display.Dispose();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _tray.Dispose();
            _icon.Dispose();
            _trayIcon.Dispose();
        }
        base.Dispose(disposing);
    }
}
