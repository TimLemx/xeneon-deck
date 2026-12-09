using System.Text.Json.Nodes;
using XeneonDeck.Integrations;

namespace XeneonDeck.Integrations.Window;

/// <summary>
/// Fenster andocken (Widgets mit "native": "window"): Fensterliste, Andocken, Loesen und die Platzierung
/// der Fenster in ihren Kacheln (<see cref="WindowDock"/>).
/// </summary>
internal sealed class WindowIntegration : IHostIntegration
{
    /// <summary>Hoehe der Leiste ueber dem Fenster, gleich --bar in web/widgets/window/style.css.</summary>
    private const int Bar = 64;

    private readonly WindowDock _windows = new();
    private readonly Dictionary<string, JsonArray> _lists = new();
    private EdgeLayout? _layout;

    public WindowIntegration() => _windows.Changed += () => Changed?.Invoke();

    public string Name => "window";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings)
    {
        var st = _windows.State(widgetId);
        if (_lists.TryGetValue(widgetId, out var list)) st["list"] = list.DeepClone();
        return st;
    }

    public IEnumerable<Rectangle> SwipeZones => _windows.ScreenRects;

    /// <summary>Ohne Edge bleiben die Fenster, wo sie sind (sonst vergaesse WindowDock die Zuordnung).</summary>
    public void Place(EdgeLayout? layout)
    {
        _layout = layout;
        if (layout == null) return;
        var targets = new List<WindowDock.Target>();
        foreach (var t in layout.Native(Name))
        {
            var tile = t.Tile;
            if (t.Setting("showBar").Bool(true)) tile = Rectangle.FromLTRB(tile.Left, tile.Top + Bar, tile.Right, Math.Max(tile.Top + Bar, tile.Bottom));
            if (tile.Width < 50 || tile.Height < 50) continue;
            targets.Add(new WindowDock.Target(t.WidgetId, layout.Screen, tile, t.Visible, layout.BlockMouse));
        }
        _windows.SetTargets(targets);
    }

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        switch (type)
        {
            case "windowList":
                _lists[widgetId] = _windows.ListWindows(request["browsersOnly"].Bool(true));
                Changed?.Invoke();
                return true;
            case "dockWindow" when long.TryParse(request["hwnd"].Str(), out var hwnd):
                _lists.Remove(widgetId);
                Place(_layout);   // neues Widget: Kachel muss bekannt sein
                _windows.Dock(widgetId, new IntPtr(hwnd));
                Changed?.Invoke();
                return true;
            case "undockWindow":
                _windows.Undock(widgetId);
                Changed?.Invoke();
                return true;
            default:
                return false;
        }
    }

    public void Dispose() => _windows.Dispose();
}
