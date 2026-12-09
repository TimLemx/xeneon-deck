using System.Text.Json.Nodes;
using XeneonDeck.Integrations;

namespace XeneonDeck.Integrations.StreamDeck;

/// <summary>
/// Virtual Stream Deck (Widgets mit "native": "streamdeck"): holt das Fenster der Elgato-App in die Kachel
/// des ersten solchen Widgets (<see cref="StreamDeckDock"/>) und passt die Kachel auf Wunsch seiner Groesse an.
/// </summary>
internal sealed class StreamDeckIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly StreamDeckDock _dock = new();
    private EdgeLayout? _layout;
    private EdgeTile? _tile;

    public StreamDeckIntegration(IHostContext ctx)
    {
        _ctx = ctx;
        _dock.Changed += () =>
        {
            FitTile();
            Changed?.Invoke();
        };
    }

    public string Name => "streamdeck";
    public event Action? Changed;

    public JsonNode? StateFor(string widgetId, bool forSettings) =>
        widgetId == _tile?.WidgetId ? _dock.Status.DeepClone() : null;

    public IEnumerable<Rectangle> SwipeZones => _dock.ScreenRect is { } r ? [r] : [];

    public void Place(EdgeLayout? layout)
    {
        _layout = layout;
        _tile = layout?.Native(Name).FirstOrDefault(t => !t.Tile.IsEmpty);
        _dock.SetTarget(_tile is { } t && layout != null
            ? new StreamDeckDock.Target(t.WidgetId, layout.Screen, t.Tile, t.Setting("windowTitle").Str() ?? "",
                t.Setting("align").Str() ?? "center", t.Setting("noActivate").Bool(true), t.Visible)
            : null);
    }

    /// <summary>
    /// "Kachel an Stream Deck anpassen": Kachel = Groesse des Virtual Stream Deck + Innenabstand + Widget-Abstand,
    /// auf ganze Rasterfelder aufgerundet (gleiches Raster wie im Layout-Editor).
    /// </summary>
    private void FitTile()
    {
        if (_tile is not { } t || _layout is not { } layout || !t.Setting("autoSize").Bool(true)) return;
        var st = _dock.Status;
        if (!st["found"].Bool() || st["w"] is null || st["h"] is null) return;

        int pad = t.Setting("padding").Int(16);
        int grid = layout.Grid;
        static int Up(int v, int g) => (v + g - 1) / g * g;

        var canvas = layout.Screen.Size;
        int nw = Math.Min(canvas.Width, Up(st["w"].Int() + 2 * pad + layout.Gap, grid));
        int nh = Math.Min(canvas.Height, Up(st["h"].Int() + 2 * pad + layout.Gap, grid));
        var old = t.Bounds;
        if (nw == old.Width && nh == old.Height) return;

        // Rechtsbuendige Kachel bleibt am rechten Rand, sonst links verankert; vertikal mittig, auf Raster
        int x = old.Right >= canvas.Width ? canvas.Width - nw : old.X;
        int y = (int)Math.Round((old.Y + (old.Height - nh) / 2.0) / grid) * grid;
        x = Math.Clamp(x, 0, canvas.Width - nw);
        y = Math.Clamp(y, 0, canvas.Height - nh);

        Log.Write($"Stream-Deck-Kachel an Deck angepasst: {nw}x{nh}");
        _ctx.MoveTile(t.WidgetId, new Rectangle(x, y, nw, nh));
    }

    public void Dispose() => _dock.Dispose();
}
