using System.Text.Json.Nodes;
using XeneonDeck.Integrations;

namespace XeneonDeck.Integrations.Window;

/// <summary>
/// Fenster andocken (Widgets mit "native": "window"): Fensterliste, Andocken, Loesen, die Platzierung
/// der Fenster in ihren Kacheln (<see cref="WindowDock"/>) und das Tastenkuerzel, das die Leiste ein- und ausblendet.
/// </summary>
internal sealed class WindowIntegration : IHostIntegration
{
    /// <summary>Hoehe der Leiste ueber dem Fenster, gleich --bar in web/widgets/window/style.css.</summary>
    private const int Bar = 64;

    private readonly IHostContext _ctx;
    private readonly WindowDock _windows = new();
    private readonly Dictionary<string, JsonArray> _lists = new();
    /// <summary>Tastenkuerzel "barHotkey" je Kachel; Taken = Windows hat es nicht hergegeben.</summary>
    private readonly Dictionary<string, (GlobalHotkey Key, bool Taken)> _hotkeys = new();
    private EdgeLayout? _layout;

    public WindowIntegration(IHostContext ctx)
    {
        _ctx = ctx;
        _windows.Changed += () => Changed?.Invoke();
    }

    public string Name => "window";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings)
    {
        var st = _windows.State(widgetId);
        if (_lists.TryGetValue(widgetId, out var list)) st["list"] = list.DeepClone();
        if (forSettings && _hotkeys.TryGetValue(widgetId, out var hk) && hk.Taken) st["hotkeysTaken"] = new JsonArray("barHotkey");
        return st;
    }

    public IEnumerable<Rectangle> SwipeZones => _windows.ScreenRects;

    /// <summary>Ohne Edge bleiben die Fenster, wo sie sind (sonst vergaesse WindowDock die Zuordnung).</summary>
    public void Place(EdgeLayout? layout)
    {
        _layout = layout;
        PlaceHotkeys(layout);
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

    /// <summary>Kuerzel der Kacheln anmelden; ohne Edge keine (anderen Programmen lassen).</summary>
    private void PlaceHotkeys(EdgeLayout? layout)
    {
        var wanted = (layout?.Native(Name) ?? [])
            .Select(t => (t.WidgetId, Combo: t.Setting("barHotkey").Str() ?? ""))
            .Where(x => x.Combo.Length > 0)
            .ToDictionary(x => x.WidgetId, x => x.Combo);
        bool changed = false;
        foreach (var id in _hotkeys.Keys.Where(k => !wanted.ContainsKey(k)).ToList())
        {
            changed |= _hotkeys[id].Taken;
            _hotkeys[id].Key.Dispose();
            _hotkeys.Remove(id);
        }
        foreach (var (id, combo) in wanted)
        {
            if (!_hotkeys.TryGetValue(id, out var hk))
            {
                hk = (new GlobalHotkey(), false);
                var widgetId = id;
                hk.Key.Pressed += () => ToggleBar(widgetId);
            }
            var taken = !hk.Key.Set(combo);
            changed |= taken != hk.Taken;
            _hotkeys[id] = (hk.Key, taken);
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Leiste der Kachel ein- oder ausblenden, wie der Schalter in den Einstellungen.</summary>
    private void ToggleBar(string widgetId)
    {
        var tile = _layout?.Native(Name).FirstOrDefault(t => t.WidgetId == widgetId);
        if (tile == null) return;
        _ctx.SetWidgetSetting(widgetId, "showBar", !tile.Setting("showBar").Bool(true));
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

    public void Dispose()
    {
        foreach (var hk in _hotkeys.Values) hk.Key.Dispose();
        _hotkeys.Clear();
        _windows.Dispose();
    }
}
