using System.Text.Json.Nodes;
using Microsoft.Win32;
using XeneonDeck.Integrations;

namespace XeneonDeck;

/// <summary>Steuert alles: Tray-Symbol, Edge-Fenster, Einstellungen, Maus-Sperre.</summary>
internal sealed class TrayApp : ApplicationContext, IHostContext
{
    public static bool Exiting { get; private set; }
    public static bool DevMode { get; private set; }

    private readonly ConfigStore _config = new();
    private readonly MouseGuard _guard = new();
    private readonly EdgeWindow _edge;
    private readonly NotifyIcon _tray;
    private readonly Icon _icon;
    private readonly ToolStripMenuItem _mouseItem;
    private readonly SynchronizationContext _ui;
    private SettingsWindow? _settings;
    private FolderWatcher? _webWatcher;
    private FolderWatcher? _userWidgetWatcher;
    private Screen? _edgeScreen;
    private bool _warnedMissing;
    private readonly StreamDeckDock _dock = new();
    private RawTouch? _touch;
    private readonly MouseButton _mouseButton = new();
    private readonly WindowDock _windows = new();
    /// <summary>Host-Funktionen fuer Widgets (Twitch, Discord, Spotify, Fenster ...), siehe Integrations/.</summary>
    private readonly List<IHostIntegration> _integrations;
    /// <summary>Hoehe der Leiste ueber einem angedockten Fenster (CSS-Pixel = Bildschirmpixel auf dem Edge).</summary>
    private const int WindowBar = 64;
    private System.Windows.Forms.Timer? _nativeTimer;
    private List<Rectangle> _swipeZones = new();
    private List<(Rectangle Rect, string WidgetId, string Id)> _tapZones = new();
    private int _currentPage;
    private readonly System.Windows.Forms.Timer _wallpaperTimer;
    private JsonObject? _wallpaper;
    private string _wallpaperScreen = "";

    public TrayApp(EventWaitHandle showSettingsSignal)
    {
        _ui = SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        var (webRoot, isSource) = AppPaths.ResolveWebRoot();
        WebHost.WebRoot = webRoot;
        DevMode = isSource;
        Log.Write($"Start. Web-Ordner: {webRoot}{(isSource ? " (Quellordner, Live-Neuladen aktiv)" : "")}");

        _config.SecretKeysOf = SecretKeysOf;
        _config.Load();
        _icon = AppIcon.Create();

        _mouseItem = new ToolStripMenuItem("Maus auf dem Edge sperren", null, (_, _) => ToggleMouseBlock()) { CheckOnClick = false };
        var menu = new ContextMenuStrip();
        menu.Items.Add("Einstellungen…", null, (_, _) => ShowSettings());
        menu.Items.Add(_mouseItem);
        menu.Items.Add("Edge neu laden", null, (_, _) => _edge!.Reload());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Entwicklertools (Edge)", null, (_, _) => _edge!.OpenDevTools());
        menu.Items.Add("Log-Datei öffnen", null, (_, _) => OpenLog());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => ExitApp());
        menu.Opening += (_, _) => _mouseItem.Checked = _config.BlockMouse;

        _tray = new NotifyIcon { Icon = _icon, Text = "Xeneon Deck", ContextMenuStrip = menu, Visible = true };
        _tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };

        _guard.Start();

        _edge = new EdgeWindow();
        _edge.MessageReceived += msg => HandleMessage(msg, fromSettings: false);
        _dock.Changed += OnDockChanged;
        // Wischgesten ueber fremden Fenstern (Stream Deck, Twitch-Video) systemweit erkennen
        try
        {
            _touch = new RawTouch();
            _touch.Swipe += OnNativeSwipe;
            _touch.Tap += OnNativeTap;
            _touch.VSwipe += OnNativeVSwipe;
        }
        catch (Exception ex) { Log.Write("RawTouch nicht verfuegbar: " + ex.Message); }
        _mouseButton.Toggled += ToggleMouseBlock;
        // Discord meldet beim Sprechen sehr haeufig Aenderungen -> gebuendelt weitergeben
        _nativeTimer = new System.Windows.Forms.Timer { Interval = 60 };
        _nativeTimer.Tick += (_, _) => { _nativeTimer.Stop(); PushNative(); };
        _integrations = HostIntegrations.Create(this, _windows);
        foreach (var integration in _integrations)
            integration.Changed += () => { if (!_nativeTimer.Enabled) _nativeTimer.Start(); };
        ApplyPlacement();
        if (_edgeScreen == null) ShowSettings();

        SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;

        // Diashow & Co.: Hintergrund regelmaessig pruefen
        _wallpaperTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _wallpaperTimer.Tick += (_, _) => RefreshWallpaper();
        _wallpaperTimer.Start();
        // Beim Entwickeln: Aenderungen im web-Ordner laden Edge (und bei Bedarf die Einstellungen) neu
        if (DevMode) _webWatcher = FolderWatcher.TryCreate(webRoot, 350, _ui, OnWebFolderChanged);
        // Eigene Widgets immer beobachten: ein hineinkopiertes Widget erscheint ohne Neustart unter "+ Widget"
        _userWidgetWatcher = FolderWatcher.TryCreate(WidgetCatalog.UserDir, 500, _ui, OnUserWidgetsChanged);

        // Zweiter Start der EXE -> Einstellungen dieses Prozesses oeffnen.
        ThreadPool.RegisterWaitForSingleObject(showSettingsSignal,
            (_, _) => _ui.Post(_ => ShowSettings(), null), null, Timeout.Infinite, false);
    }

    // ---------------------------------------------------------------- Bildschirm

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        _ui.Post(_ => { ApplyPlacement(); PushStatusToSettings(); }, null);

    private void OnUserPreferenceChanged(object? sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category is UserPreferenceCategory.Desktop or UserPreferenceCategory.General)
            _ui.Post(_ => RefreshWallpaper(), null);
    }

    /// <summary>Hintergrund neu einlesen und nur bei Aenderung an die Shell schicken.</summary>
    private void RefreshWallpaper()
    {
        if (_edgeScreen == null) return;
        var next = WallpaperService.Describe(_edgeScreen.Bounds);
        if (_wallpaper != null && next.ToJsonString() == _wallpaper.ToJsonString()) return;
        _wallpaper = next;
        PushToEdge();
    }

    private static bool LooksLikeEdge(Rectangle b) =>
        (b.Width == 2560 && b.Height == 720) || (b.Width == 720 && b.Height == 2560) ||
        (Math.Max(b.Width, b.Height) >= 3.2 * Math.Min(b.Width, b.Height));

    private Screen? FindEdgeScreen()
    {
        var screens = Screen.AllScreens;
        var wanted = _config.Display;
        if (!string.Equals(wanted, "auto", StringComparison.OrdinalIgnoreCase))
            return screens.FirstOrDefault(s => string.Equals(s.DeviceName, wanted, StringComparison.OrdinalIgnoreCase));
        return screens.FirstOrDefault(s => !s.Primary && LooksLikeEdge(s.Bounds));
    }

    private void ApplyPlacement()
    {
        _edgeScreen = FindEdgeScreen();
        if (_edgeScreen == null)
        {
            _edge.Place(Rectangle.Empty, [], false);
            _guard.SetZone(null);
            _mouseButton.Place(Rectangle.Empty, false, 96);
            _dock.SetTarget(null);
            if (!_warnedMissing)
            {
                _warnedMissing = true;
                _tray.ShowBalloonTip(5000, "Xeneon Deck", "Xeneon Edge nicht gefunden. Bildschirm in den Einstellungen wählen.", ToolTipIcon.Warning);
            }
        }
        else
        {
            _warnedMissing = false;
            var b = _edgeScreen.Bounds;
            var key = _edgeScreen.DeviceName + b;
            if (_wallpaper == null || key != _wallpaperScreen)
            {
                _wallpaperScreen = key;
                _wallpaper = WallpaperService.Describe(b);
            }
            _dock.SetTarget(DockTarget(b));
            _windows.SetTargets(WindowTargets(b));
            UpdateHoles();
            _guard.SetZone(_config.BlockMouse ? b : null);
            _edge.AllowFocus = !_config.BlockMouse;
            if (_touch != null) _touch.Screen = b;
            // Knopf in einer Ecke: Maus erlauben/sperren (abschaltbar, Ecke waehlbar in den Einstellungen)
            bool showButton = _config.Root["mouseButton"] is not JsonValue mb || !mb.TryGetValue<bool>(out var sb) || sb;
            string? corner = _config.Root["mouseButtonCorner"] is JsonValue mc && mc.TryGetValue<string>(out var cs) ? cs : null;
            _mouseButton.Place(showButton ? b : Rectangle.Empty, !_config.BlockMouse, _edge.DeviceDpi, corner);
        }
        PushToEdge();
    }

    /// <summary>Freie Bereiche + angedocktes Virtual Stream Deck aus dem Edge-Fenster ausschneiden.</summary>
    private void UpdateHoles()
    {
        if (_edgeScreen == null) return;
        var b = _edgeScreen.Bounds;
        var holes = _config.ReservedOn(_currentPage)
            .Select(r => Rectangle.Intersect(r, new Rectangle(0, 0, b.Width, b.Height)))
            .Where(r => !r.IsEmpty)
            .ToList();
        _edge.Place(b, holes, _config.AlwaysOnTop);
    }

    /// <summary>Wischen, das auf dem Stream Deck oder einem gemeldeten Video-Bereich begann -> Seite wechseln.</summary>
    private void OnNativeSwipe(Point start, int dir)
    {
        bool inZone = _dock.ScreenRect is { } d && d.Contains(start) || _swipeZones.Any(z => z.Contains(start))
                      || _windows.ScreenRects.Any(z => z.Contains(start));
        if (inZone) _edge.Post(new JsonObject { ["type"] = "swipe", ["dir"] = dir });
    }

    /// <summary>
    /// Senkrechtes Wischen in einem gemeldeten Video-Bereich (z. B. Twitch-Player) -> Widget-Stapel an dieser
    /// Stelle wechseln. Ueber normalen Widgets erkennt das die Seite selbst (shared/deck.js).
    /// </summary>
    private void OnNativeVSwipe(Point start, int dir)
    {
        if (_edgeScreen == null || !_swipeZones.Any(z => z.Contains(start))) return;
        var eb = _edgeScreen.Bounds;
        _edge.Post(new JsonObject { ["type"] = "vswipe", ["dir"] = dir, ["x"] = start.X - eb.X, ["y"] = start.Y - eb.Y });
    }

    /// <summary>
    /// Antippen eines vom Widget gemeldeten Knopfes, egal welches Fenster Windows die Beruehrung gibt
    /// (neben angedockten Fenstern landet ein Finger sonst oft beim fremden Fenster).
    /// </summary>
    private void OnNativeTap(Point p)
    {
        foreach (var z in _tapZones)
            if (z.Rect.Contains(p)) { _edge.Post(new JsonObject { ["type"] = "tap", ["widgetId"] = z.WidgetId, ["id"] = z.Id }); return; }
    }

    private void OnDockChanged()
    {
        if (FitDockTile())
        {
            // Kachel hat jetzt die Groesse des Stream Decks: alles neu anordnen
            ApplyPlacement();
            PushStateToSettings();
        }
        PushNative();
    }

    private void PushNative()
    {
        _edge.Post(new JsonObject { ["type"] = "native", ["native"] = NativeJson() });
        _settings?.Post(new JsonObject { ["type"] = "native", ["native"] = NativeJson(forSettings: true) });
    }

    /// <summary>
    /// Zustand vom Host je Widget-Id (kommt im Widget per Deck.onHost an). Welches Widget was bekommt,
    /// entscheidet sein Manifest: "auth", "native" bzw. "host" = Name einer Integration -> data[Name].
    /// Ausnahme: das Virtual Stream Deck ("native": "streamdeck") steht direkt in data (aeltestes Format).
    /// Die Einstellungen (forSettings) bekommen keine Tokens.
    /// </summary>
    private JsonObject NativeJson(bool forSettings = false)
    {
        var o = new JsonObject();
        if (_dockWidgetId != null) o[_dockWidgetId] = _dock.Status.DeepClone();
        var manifests = Manifests();
        foreach (var w in _config.Widgets)
        {
            var type = Text(w["type"]);
            var id = Text(w["id"]);
            if (id == null || type == null || manifests[type] is not JsonObject m) continue;

            JsonObject Entry()
            {
                if (o[id] is JsonObject e) return e;
                var created = new JsonObject();
                o[id] = created;
                return created;
            }

            foreach (var name in new[] { Text(m["auth"]), Text(m["native"]), Text(m["host"]) })
            {
                if (name == null) continue;
                var integration = _integrations.FirstOrDefault(i => i.Name == name);
                if (integration?.StateFor(id, forSettings) is { } state) Entry()[name] = state;
            }
        }
        return o;
    }

    private string? _dockWidgetId;

    /// <summary>
    /// "Kachel an Stream Deck anpassen": Kachel = Groesse des Virtual Stream Deck + Innenabstand + Widget-Abstand.
    /// Liefert true, wenn sich die Kachel geaendert hat.
    /// </summary>
    private bool FitDockTile()
    {
        if (_dockWidgetId == null || _edgeScreen == null) return false;
        var st = _dock.Status;
        if (st["found"] is not JsonValue fv || !fv.TryGetValue<bool>(out var found) || !found) return false;
        if (st["w"] is not JsonValue wv || st["h"] is not JsonValue hv) return false;
        int deckW = wv.GetValue<int>(), deckH = hv.GetValue<int>();

        var w = _config.Widgets.FirstOrDefault(x => Text(x["id"]) == _dockWidgetId);
        if (w == null || Manifests()[Text(w["type"]) ?? ""] is not JsonObject m) return false;

        if (ConfigStore.Setting(w, m, "autoSize") is JsonValue av && av.TryGetValue<bool>(out var auto) && !auto) return false;
        int pad = ConfigStore.Setting(w, m, "padding") is JsonValue pv && pv.TryGetValue<double>(out var pd) ? (int)Math.Round(pd) : 16;
        int gap = _config.Gap;

        // Auf ganze Rasterfelder aufrunden (gleiches Raster wie im Layout-Editor), Deck bleibt mittig
        int grid = _config.Grid;
        static int Up(int v, int g) => (v + g - 1) / g * g;

        var canvas = Canvas;
        int nw = Math.Min(canvas.Width, Up(deckW + 2 * pad + gap, grid));
        int nh = Math.Min(canvas.Height, Up(deckH + 2 * pad + gap, grid));
        int x = ConfigStore.Int(w, "x"), y = ConfigStore.Int(w, "y");
        int ow = ConfigStore.Int(w, "w"), oh = ConfigStore.Int(w, "h");
        if (nw == ow && nh == oh) return false;

        // Rechtsbuendige Kachel bleibt am rechten Rand, sonst links verankert; vertikal mittig, auf Raster
        if (x + ow >= canvas.Width) x = canvas.Width - nw;
        y = (int)Math.Round((y + (oh - nh) / 2.0) / grid) * grid;
        x = Math.Clamp(x, 0, canvas.Width - nw);
        y = Math.Clamp(y, 0, canvas.Height - nh);

        w["x"] = x; w["y"] = y; w["w"] = nw; w["h"] = nh;
        _config.Save();
        Log.Write($"Stream-Deck-Kachel an Deck angepasst: {nw}x{nh}");
        return true;
    }

    /// <summary>Erstes Widget vom Typ "streamdeck": Kachel (wie in der Shell: Abstand abgezogen) und Optionen.</summary>
    private StreamDeckDock.Target? DockTarget(Rectangle edge)
    {
        _dockWidgetId = null;
        var manifests = Manifests();

        foreach (var w in _config.Widgets)
        {
            var type = Text(w["type"]);
            if (type == null || manifests[type] is not JsonObject m || Text(m["native"]) != "streamdeck") continue;
            var visible = ConfigStore.Int(w, "page") == _currentPage;
            var id = Text(w["id"]) ?? "streamdeck";
            var tile = _config.TileOf(w, edge.Size);
            if (tile.IsEmpty) return null;

            _dockWidgetId = id;
            var noActivate = ConfigStore.Setting(w, m, "noActivate") is not JsonValue nv || !nv.TryGetValue<bool>(out var na) || na;
            return new StreamDeckDock.Target(id, edge, tile, Text(ConfigStore.Setting(w, m, "windowTitle")) ?? "",
                Text(ConfigStore.Setting(w, m, "align")) ?? "center", noActivate, visible);
        }
        return null;
    }

    /// <summary>Alle Widgets vom Typ "window": Kachel ohne Leiste, Seite sichtbar?, Fokus wie das Edge.</summary>
    private List<WindowDock.Target> WindowTargets(Rectangle edge)
    {
        var list = new List<WindowDock.Target>();
        var manifests = Manifests();
        foreach (var w in _config.Widgets)
        {
            var type = Text(w["type"]);
            if (type == null || manifests[type] is not JsonObject m || Text(m["native"]) != "window") continue;
            var id = Text(w["id"]);
            if (id == null) continue;
            var tile = _config.TileOf(w, edge.Size);
            bool bar = !(ConfigStore.Setting(w, m, "showBar") is JsonValue sb && sb.TryGetValue<bool>(out var show) && !show);
            if (bar) tile = new Rectangle(tile.X, tile.Y + WindowBar, tile.Width, Math.Max(0, tile.Height - WindowBar));
            if (tile.Width < 50 || tile.Height < 50) continue;
            list.Add(new WindowDock.Target(id, edge, tile, ConfigStore.Int(w, "page") == _currentPage, _config.BlockMouse));
        }
        return list;
    }

    private static string? Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private Size Canvas => _edgeScreen?.Bounds.Size ?? new Size(2560, 720);

    // ---------------------------------------------------------------- Nachrichten

    /// <summary>Alle Widget-Manifeste (siehe <see cref="WidgetCatalog"/>). Nur lesen – fuer Nachrichten DeepClone().</summary>
    private static JsonObject Manifests() => WidgetCatalog.Manifests;

    private static void InvalidateManifests() => WidgetCatalog.Invalidate();

    /// <summary>Geheime Einstellungen eines Widget-Typs: "secret": true oder Typ "spotify" (enthaelt Secret und Token).</summary>
    private IReadOnlyCollection<string> SecretKeysOf(string type)
    {
        if (Manifests()[type]?["properties"] is not JsonArray props) return [];
        return props.OfType<JsonObject>()
            .Where(p => p["secret"] is JsonValue sv && sv.TryGetValue<bool>(out var secret) && secret || Text(p["type"]) == "spotify")
            .Select(p => Text(p["key"]))
            .OfType<string>()
            .ToList();
    }

    private JsonObject CanvasJson() => new() { ["width"] = Canvas.Width, ["height"] = Canvas.Height };

    private void PushToEdge() => _edge.Post(new JsonObject
    {
        ["type"] = "config",
        ["config"] = _config.Root.DeepClone(),
        ["manifests"] = Manifests().DeepClone(),
        ["canvas"] = CanvasJson(),
        ["wallpaper"] = _wallpaper?.DeepClone(),
        ["native"] = NativeJson(),
    });

    /// <summary>Nur Bildschirm-Status (ohne Konfiguration), damit laufende Eingaben nicht gestoert werden.</summary>
    private void PushStatusToSettings() => _settings?.Post(new JsonObject
    {
        ["type"] = "status",
        ["screens"] = ScreensJson(),
        ["edgeScreen"] = _edgeScreen?.DeviceName,
        ["canvas"] = CanvasJson(),
        ["blockMouse"] = _config.BlockMouse,
        ["native"] = NativeJson(),
    });

    private static JsonArray ScreensJson()
    {
        var screens = new JsonArray();
        foreach (var s in Screen.AllScreens)
        {
            screens.Add(new JsonObject
            {
                ["id"] = s.DeviceName,
                ["primary"] = s.Primary,
                ["x"] = s.Bounds.X, ["y"] = s.Bounds.Y, ["w"] = s.Bounds.Width, ["h"] = s.Bounds.Height,
                ["looksLikeEdge"] = LooksLikeEdge(s.Bounds),
            });
        }
        return screens;
    }

    private void PushStateToSettings()
    {
        if (_settings == null) return;
        var screens = ScreensJson();
        _settings.Post(new JsonObject
        {
            ["type"] = "state",
            ["config"] = _config.Root.DeepClone(),
            ["manifests"] = Manifests().DeepClone(),
            ["canvas"] = CanvasJson(),
            ["screens"] = screens,
            ["edgeScreen"] = _edgeScreen?.DeviceName,
            ["autostart"] = SystemTweaks.Autostart,
            ["taskbarAllDisplays"] = SystemTweaks.TaskbarOnAllDisplays,
            ["devMode"] = DevMode,
            ["extensions"] = new JsonArray(WebHost.Extensions.Select(e => (JsonNode)new JsonObject
            {
                ["id"] = e.Id, ["name"] = e.Name, ["hasOptions"] = e.Options != null,
            }).ToArray()),
            ["version"] = Application.ProductVersion.Split('+')[0],
            ["redirectUri"] = SpotifyConnect.RedirectUri,
            ["native"] = NativeJson(),
            ["widgetFolder"] = WidgetCatalog.UserDir,
            ["userWidgets"] = new JsonArray(WidgetCatalog.UserTypes.Order().Select(t => (JsonNode)t).ToArray()),
            ["widgetProblems"] = new JsonArray(WidgetCatalog.Problems.Select(p => (JsonNode)new JsonObject
            {
                ["folder"] = p.Folder, ["name"] = Path.GetFileName(p.Folder), ["reason"] = p.Reason, ["user"] = p.User,
            }).ToArray()),
        });
    }

    private void HandleMessage(JsonObject msg, bool fromSettings)
    {
        var type = msg["type"]?.GetValue<string>();
        try
        {
            switch (type)
            {
                case "ready":
                    // Neu geladene Seite: Manifeste frisch einlesen (neue/geaenderte Widgets ohne Neustart)
                    InvalidateManifests();
                    if (fromSettings) PushStateToSettings(); else PushToEdge();
                    break;

                case "saveConfig" when fromSettings && msg["config"] is JsonObject cfg:
                    _config.Replace((JsonObject)cfg.DeepClone());
                    _edge.PruneBrowsers(((_config.Root["widgets"] as JsonArray) ?? [])
                        .OfType<JsonObject>().Select(w => Text(w["id"]) ?? "").ToHashSet());
                    ApplyPlacement();
                    PushStatusToSettings();
                    break;

                case "setAutostart" when fromSettings:
                    SystemTweaks.Autostart = msg["on"]?.GetValue<bool>() == true;
                    PushStateToSettings();
                    break;

                case "setTaskbarAllDisplays" when fromSettings:
                    SystemTweaks.TaskbarOnAllDisplays = msg["on"]?.GetValue<bool>() == true;
                    PushStateToSettings();
                    break;

                case "reloadEdge":
                    _edge.Reload();
                    break;

                case "devtools":
                    if (fromSettings && msg["target"]?.GetValue<string>() == "settings") _settings?.OpenDevTools();
                    else _edge.OpenDevTools();
                    break;

                case "openUrl":
                    if (msg["url"]?.GetValue<string>() is { } url) WebHost.OpenExternal(url);
                    break;

                case "page" when !fromSettings:
                    // Seite auf dem Edge gewechselt: Stream Deck parken/holen, freie Bereiche der Seite ausschneiden
                    _currentPage = msg["index"]?.GetValue<int>() ?? 0;
                    if (_edgeScreen != null)
                    {
                        _dock.SetTarget(DockTarget(_edgeScreen.Bounds));
                        _windows.SetTargets(WindowTargets(_edgeScreen.Bounds));
                    }
                    UpdateHoles();
                    break;

                case "widgetRequest" when !fromSettings && msg["request"] is JsonObject req && Text(msg["widgetId"]) is { } rwid:
                    HandleWidgetRequest(rwid, req);
                    break;

                case "browser" when !fromSettings && Text(msg["widgetId"]) is { } wid:
                {
                    // Browser-Widget: Shell meldet Position (Fensterpixel) und Sichtbarkeit
                    var r = msg["rect"] as JsonObject;
                    var rect = r == null ? Rectangle.Empty : new Rectangle(
                        ConfigStore.Int(r, "x"), ConfigStore.Int(r, "y"), ConfigStore.Int(r, "w"), ConfigStore.Int(r, "h"));
                    var tr = msg["tile"] as JsonObject;
                    var tile = tr == null ? Rectangle.Empty : new Rectangle(
                        ConfigStore.Int(tr, "x"), ConfigStore.Int(tr, "y"), ConfigStore.Int(tr, "w"), ConfigStore.Int(tr, "h"));
                    var burl = Text(msg["url"]) ?? "";
                    if (!burl.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                        !burl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) burl = "https://m.youtube.com/";
                    var zoom = msg["zoom"] is JsonValue zv && zv.TryGetValue<double>(out var z) ? Math.Clamp(z, 0.5, 3) : 1;
                    _edge.SetBrowser(wid, rect, tile, msg["visible"]?.GetValue<bool>() == true && !rect.IsEmpty,
                        ConfigStore.Int(msg.AsObject(), "radius"), burl, msg["mobile"]?.GetValue<bool>() != false, zoom);
                    break;
                }

                case "swipeZones" when !fromSettings && _edgeScreen != null:
                {
                    var eb = _edgeScreen.Bounds;
                    _swipeZones = (msg["zones"] as JsonArray ?? []).OfType<JsonObject>()
                        .Select(z => new Rectangle(eb.X + ConfigStore.Int(z, "x"), eb.Y + ConfigStore.Int(z, "y"), ConfigStore.Int(z, "w"), ConfigStore.Int(z, "h")))
                        .Where(r => r.Width > 0 && r.Height > 0).ToList();
                    break;
                }

                case "tapZones" when !fromSettings && _edgeScreen != null:
                {
                    var eb = _edgeScreen.Bounds;
                    _tapZones = (msg["zones"] as JsonArray ?? []).OfType<JsonObject>()
                        .Select(z => (new Rectangle(eb.X + ConfigStore.Int(z, "x"), eb.Y + ConfigStore.Int(z, "y"), ConfigStore.Int(z, "w"), ConfigStore.Int(z, "h")),
                            Text(z["widgetId"]) ?? "", Text(z["id"]) ?? ""))
                        .Where(z => z.Item1.Width > 0 && z.Item1.Height > 0 && z.Item2.Length > 0).ToList();
                    break;
                }

                case "openExtension" when fromSettings:
                {
                    var ext = WebHost.Extensions.FirstOrDefault(e => e.Id == Text(msg["id"]));
                    if (ext.Id != null && ext.Options != null)
                        OpenWebLogin($"chrome-extension://{ext.Id}/{ext.Options}", ext.Name + " – Einstellungen");
                    break;
                }

                case "openWidgetFolder" when fromSettings:
                    OpenWidgetFolder();
                    break;

                case "installWidget" when fromSettings:
                    InstallWidgetFromZip();
                    break;

                case "removeWidget" when fromSettings && Text(msg["widgetType"]) is { } removeType:
                    WidgetChanged(WidgetInstaller.Remove(removeType, WidgetCatalog.UserDir));
                    break;

                case "webLogin" when fromSettings:
                    OpenWebLogin(Text(msg["url"]) ?? "", Text(msg["title"]) ?? "Anmelden");
                    break;

                case "showPage" when fromSettings:
                    // In den Einstellungen gewaehlte Seite auch auf dem Edge zeigen
                    _edge.Post(new JsonObject { ["type"] = "showPage", ["index"] = msg["index"]?.GetValue<int>() ?? 0 });
                    break;

                case "log":
                    Log.Write("Web: " + msg["text"]?.ToString());
                    break;

                case not null when fromSettings:
                    // Anmeldungen usw. der Integrationen (twitchConnect, discordConnect, spotifyConnect ...)
                    if (!_integrations.Any(i => i.HandleSettingsMessage(type, msg)))
                        Log.Write($"Unbekannte Nachricht der Einstellungen: {type}");
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write($"Nachricht '{type}' fehlgeschlagen: {ex}");
        }
    }

    /// <summary>
    /// Bitten eines Widgets an den Host: im Widget <c>Deck.request({ type: ..., ... })</c>.
    /// "browser", "swipeZone" und "tapZones" beantwortet schon die Shell, sie kommen hier nicht an.
    /// Alles Widget-spezifische erledigen die Integrationen (Integrations/).
    /// </summary>
    private void HandleWidgetRequest(string widgetId, JsonObject req)
    {
        var type = Text(req["type"]);
        switch (type)
        {
            case null:
                break;

            case "log" when Text(req["text"]) is { } logText:
                // Diagnose aus Widgets, gekuerzt
                Log.Write($"Widget {widgetId}: {logText[..Math.Min(400, logText.Length)]}");
                break;

            case "browserCmd":
                _edge.BrowserCommand(widgetId, Text(req["action"]) ?? "");
                break;

            default:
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

    void IHostContext.UpdateDocks()
    {
        if (_edgeScreen != null) _windows.SetTargets(WindowTargets(_edgeScreen.Bounds));
    }

    private WebLoginWindow? _webLogin;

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
            _edge.PruneBrowsers(Array.Empty<string>());
            _edge.Reload();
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
        _config.Root["blockMouse"] = !_config.BlockMouse;
        _config.Save();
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
        catch { }
    }

    /// <summary>
    /// Eigene Widgets geaendert: Manifeste neu lesen. Das Edge nur neu laden, wenn ein benutztes Widget betroffen ist
    /// (sonst liefen z. B. Videos neu an); die Einstellungen bekommen nur den neuen Zustand.
    /// </summary>
    private void OnUserWidgetsChanged(IReadOnlyCollection<string> paths)
    {
        InvalidateManifests();
        var root = Path.GetFullPath(WidgetCatalog.UserDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var changed = paths
            .Where(p => p.StartsWith(root, StringComparison.OrdinalIgnoreCase))
            .Select(p => p[root.Length..].Split(Path.DirectorySeparatorChar)[0])
            .ToHashSet(StringComparer.Ordinal);
        if (_config.Widgets.Any(w => Text(w["type"]) is { } t && changed.Contains(t))) _edge.Reload();
        else PushToEdge();
        PushStateToSettings();
    }

    private void OnWebFolderChanged(IReadOnlyCollection<string> paths)
    {
        InvalidateManifests();
        _edge.Reload();
        var sep = Path.DirectorySeparatorChar;
        if (paths.Any(p => p.Contains(sep + "settings" + sep) || p.Contains(sep + "shared" + sep)
                           || p.EndsWith("widget.json", StringComparison.OrdinalIgnoreCase)))
            _settings?.Reload();
    }

    private void ExitApp()
    {
        Exiting = true;
        SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        _wallpaperTimer.Dispose();
        _dock.Dispose();
        _mouseButton.Dispose();
        _windows.Dispose();
        foreach (var i in _integrations) i.Dispose();
        _touch?.Dispose();
        _webWatcher?.Dispose();
        _userWidgetWatcher?.Dispose();
        _guard.Dispose();
        _tray.Visible = false;
        _settings?.Close();
        _edge.Close();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _guard.Dispose();
            _tray.Dispose();
            _edge.Dispose();
            _icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
