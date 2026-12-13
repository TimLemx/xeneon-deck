using System.Text.Json.Nodes;
using XeneonDeck.Config;
using XeneonDeck.Integrations;
using XeneonDeck.Widgets;

namespace XeneonDeck.Edge;

/// <summary>
/// Alles, was am Edge-Bildschirm haengt: Bildschirm finden, Edge-Fenster, Maus-Sperre, Mausknopf und Tastenkuerzel dafuer, Wischen ueber
/// fremden Fenstern (RawTouch), Hintergrundbild, sichtbare Seite und die Lage der Kacheln fuer die Integrationen.
/// </summary>
internal sealed class EdgeDisplay : IDisposable
{
    private readonly ConfigStore _config;
    private readonly MouseGuard _guard = new();
    private readonly MouseButton _mouseButton = new();
    private readonly GlobalHotkey _mouseHotkey = new();
    private readonly RawTouch? _touch;
    private readonly System.Windows.Forms.Timer _wallpaperTimer;
    private IReadOnlyList<IHostIntegration> _integrations = [];
    // Von der Shell gemeldete Bereiche (Bildschirmpixel): Video-Player, Knoepfe neben angedockten Fenstern
    private List<Rectangle> _swipeZones = new();
    private List<(Rectangle Rect, string WidgetId, string Id)> _tapZones = new();
    private string _wallpaperScreen = "";

    public EdgeDisplay(ConfigStore config)
    {
        _config = config;
        _guard.Start();
        _mouseButton.Toggled += () => MouseToggleRequested?.Invoke();
        _mouseHotkey.Pressed += () => MouseToggleRequested?.Invoke();
        // Gesten ueber fremden Fenstern (Stream Deck, Twitch-Video) und ueber mehrere Widgets hinweg systemweit erkennen
        try
        {
            _touch = new RawTouch();
            _touch.Gestures.Swipe += OnSwipe;
            _touch.Gestures.VSwipe += OnVSwipe;
            _touch.Gestures.Tap += OnTap;
            _touch.Gestures.Pinch += OnPinch;
            _touch.Gestures.TwoFingerVSwipe += (start, dir) => PostVSwipe(start, dir, skipPages: true);
        }
        catch (Exception ex) { Log.Write("RawTouch nicht verfuegbar: " + ex.Message); }
        // Diashow & Co.: Hintergrund regelmaessig pruefen
        _wallpaperTimer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _wallpaperTimer.Tick += (_, _) => RefreshWallpaper();
        _wallpaperTimer.Start();
    }

    public EdgeWindow Window { get; } = new();

    /// <summary>Gefundener Edge-Bildschirm, null wenn keiner da ist.</summary>
    public Screen? Screen { get; private set; }

    /// <summary>Groesse der Shell in Edge-Pixeln (ohne Edge die Standardgroesse, damit die Einstellungen planen koennen).</summary>
    public Size Canvas => Screen?.Bounds.Size ?? new Size(2560, 720);

    public int Page { get; private set; }

    /// <summary>Die Shell zeigt die Seitenuebersicht: keine Seite ist in voller Groesse zu sehen.</summary>
    public bool Overview { get; private set; }
    public JsonObject? Wallpaper { get; private set; }

    /// <summary>Das eingestellte Tastenkuerzel ist nicht zu bekommen (meist von einem anderen Programm belegt).</summary>
    public bool MouseHotkeyTaken { get; private set; }

    /// <summary>Mausknopf in der Ecke angetippt oder Tastenkuerzel gedrueckt.</summary>
    public event Action? MouseToggleRequested;

    /// <summary>Hintergrundbild hat sich geaendert (Diashow, neues Bild).</summary>
    public event Action? WallpaperChanged;

    /// <summary>Integrationen, die angedockte Fenster auf ihre Kacheln legen (einmal beim Start).</summary>
    public void Attach(IReadOnlyList<IHostIntegration> integrations) => _integrations = integrations;

    // ---------------------------------------------------------------- Bildschirm

    public static bool LooksLikeEdge(Rectangle b) =>
        (b.Width == 2560 && b.Height == 720) || (b.Width == 720 && b.Height == 2560) ||
        (Math.Max(b.Width, b.Height) >= 3.2 * Math.Min(b.Width, b.Height));

    /// <summary>Alle Bildschirme fuer die Auswahl in den Einstellungen.</summary>
    public static JsonArray ScreensJson() => new(Screen.AllScreens.Select(s => (JsonNode)new JsonObject
    {
        ["id"] = s.DeviceName,
        ["primary"] = s.Primary,
        ["x"] = s.Bounds.X, ["y"] = s.Bounds.Y, ["w"] = s.Bounds.Width, ["h"] = s.Bounds.Height,
        ["looksLikeEdge"] = LooksLikeEdge(s.Bounds),
    }).ToArray());

    private Screen? FindScreen()
    {
        var screens = Screen.AllScreens;
        var wanted = _config.Display;
        if (!string.Equals(wanted, "auto", StringComparison.OrdinalIgnoreCase))
            return screens.FirstOrDefault(s => string.Equals(s.DeviceName, wanted, StringComparison.OrdinalIgnoreCase));
        return screens.FirstOrDefault(s => !s.Primary && LooksLikeEdge(s.Bounds));
    }

    /// <summary>Bildschirm suchen und alles darauf ausrichten (nach Start, Bildschirm- oder Einstellungsaenderung).</summary>
    public void Apply()
    {
        Screen = FindScreen();
        // Ohne Edge gibt es nichts umzuschalten: Kuerzel anderen Programmen lassen
        MouseHotkeyTaken = !_mouseHotkey.Set(Screen == null ? "" : _config.MouseHotkey);
        if (Screen == null)
        {
            Window.Place(Rectangle.Empty, false);
            _guard.SetZone(null);
            _mouseButton.Place(Rectangle.Empty, false, 96);
            foreach (var i in _integrations) i.Place(null);
            return;
        }
        var b = Screen.Bounds;
        var key = Screen.DeviceName + b;
        if (Wallpaper == null || key != _wallpaperScreen)
        {
            _wallpaperScreen = key;
            Wallpaper = WallpaperService.Describe(b);
        }
        Window.Place(b, _config.AlwaysOnTop);
        PlaceIntegrations();
        _guard.SetZone(_config.BlockMouse ? b : null);
        Window.AllowFocus = !_config.BlockMouse;
        if (_touch != null) _touch.Screen = b;
        // Knopf in einer Ecke: Maus erlauben/sperren (abschaltbar, Ecke waehlbar in den Einstellungen)
        _mouseButton.Place(_config.MouseButton ? b : Rectangle.Empty, !_config.BlockMouse, Window.DeviceDpi, _config.MouseButtonCorner);
    }

    /// <summary>Seite auf dem Edge gewechselt oder Uebersicht auf/zu: angedockte Fenster parken bzw. holen.</summary>
    public void ShowPage(int index, bool overview)
    {
        Page = index;
        Overview = overview;
        PlaceIntegrations();
    }

    /// <summary>Lage aller Kacheln an die Integrationen (angedockte Fenster folgen ihren Kacheln).</summary>
    private void PlaceIntegrations()
    {
        if (Screen == null) return;
        var screen = Screen.Bounds;
        var manifests = WidgetCatalog.Manifests;
        var tiles = _config.Widgets
            .Where(w => w["id"].Str() != null && manifests[w["type"].Str() ?? ""] is JsonObject)
            .Select(w => new EdgeTile(w["id"].Str()!, w, (JsonObject)manifests[w["type"].Str()!]!, w.Rect(),
                _config.TileOf(w, screen.Size), !Overview && w["page"].Int() == Page))
            .ToList();
        var layout = new EdgeLayout(screen, Page, _config.BlockMouse, _config.Gap, _config.Grid, tiles);
        foreach (var i in _integrations) i.Place(layout);
    }

    /// <summary>Hintergrund neu einlesen und nur bei Aenderung melden.</summary>
    public void RefreshWallpaper()
    {
        if (Screen == null) return;
        var next = WallpaperService.Describe(Screen.Bounds);
        if (Wallpaper != null && next.ToJsonString() == Wallpaper.ToJsonString()) return;
        Wallpaper = next;
        WallpaperChanged?.Invoke();
    }

    // ---------------------------------------------------------------- Gesten ueber fremden Fenstern

    /// <summary>Von der Shell gemeldete Bereiche (Edge-Pixel) in Bildschirmpixeln merken.</summary>
    public void SetSwipeZones(JsonArray? zones)
    {
        if (Screen == null) return;
        var at = Screen.Bounds.Location;
        _swipeZones = (zones ?? []).OfType<JsonObject>()
            .Select(z => { var r = z.Rect(); r.Offset(at); return r; })
            .Where(r => r.Width > 0 && r.Height > 0).ToList();
    }

    public void SetTapZones(JsonArray? zones)
    {
        if (Screen == null) return;
        var at = Screen.Bounds.Location;
        _tapZones = (zones ?? []).OfType<JsonObject>()
            .Select(z => { var r = z.Rect(); r.Offset(at); return (r, z["widgetId"].Str() ?? "", z["id"].Str() ?? ""); })
            .Where(z => z.r.Width > 0 && z.r.Height > 0 && z.Item2.Length > 0).ToList();
    }

    /// <summary>Wischen, das auf einem angedockten Fenster oder einem gemeldeten Video-Bereich begann -> Seite wechseln.</summary>
    private void OnSwipe(Point start, int dir)
    {
        bool inZone = _swipeZones.Any(z => z.Contains(start)) || _integrations.Any(i => i.SwipeZones.Any(z => z.Contains(start)));
        if (inZone) Window.Post(new JsonObject { ["type"] = "swipe", ["dir"] = dir });
    }

    /// <summary>
    /// Senkrechtes Wischen in einem gemeldeten Video-Bereich (z. B. Twitch-Player) -> Widget-Stapel an dieser
    /// Stelle wechseln. Ueber normalen Widgets erkennt das die Seite selbst (shared/deck.js).
    /// </summary>
    private void OnVSwipe(Point start, int dir)
    {
        if (_swipeZones.Any(z => z.Contains(start))) PostVSwipe(start, dir, skipPages: false);
    }

    /// <summary>Stapel an dieser Stelle wechseln; mit zwei Fingern (ueberall) an den eigenen Seiten des Widgets vorbei.</summary>
    private void PostVSwipe(Point start, int dir, bool skipPages)
    {
        if (Screen == null) return;
        var eb = Screen.Bounds;
        Window.Post(new JsonObject
        {
            ["type"] = "vswipe", ["dir"] = dir, ["x"] = start.X - eb.X, ["y"] = start.Y - eb.Y, ["skipPages"] = skipPages,
        });
    }

    /// <summary>
    /// Antippen eines vom Widget gemeldeten Knopfes, egal welches Fenster Windows die Beruehrung gibt
    /// (neben angedockten Fenstern landet ein Finger sonst oft beim fremden Fenster).
    /// </summary>
    private void OnTap(Point p)
    {
        foreach (var z in _tapZones)
            if (z.Rect.Contains(p)) { Window.Post(new JsonObject { ["type"] = "tap", ["widgetId"] = z.WidgetId, ["id"] = z.Id }); return; }
    }

    /// <summary>Zwei Finger zusammen- oder auseinandergezogen, egal wo auf dem Edge -> Shell zeigt bzw. schliesst die Seitenuebersicht.</summary>
    private void OnPinch(int dir)
    {
        if (Screen != null) Window.Post(new JsonObject { ["type"] = "pinch", ["dir"] = dir });
    }

    public void Dispose()
    {
        _wallpaperTimer.Dispose();
        _mouseButton.Dispose();
        _mouseHotkey.Dispose();
        _touch?.Dispose();
        _guard.Dispose();
        Window.Close();
        Window.Dispose();
    }
}
