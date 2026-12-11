using System.Text.Json.Nodes;
using XeneonDeck.Config;

namespace XeneonDeck.Integrations;

/// <summary>Lage auf dem Edge fuer <see cref="IHostIntegration.Place"/>.</summary>
/// <param name="Screen">Edge-Bildschirm in Bildschirmpixeln.</param>
/// <param name="Page">Gerade sichtbare Seite.</param>
/// <param name="Gap">Abstand zwischen den Kacheln.</param>
/// <param name="Grid">Raster des Layout-Editors.</param>
internal sealed record EdgeLayout(Rectangle Screen, int Page, bool BlockMouse, int Gap, int Grid, IReadOnlyList<EdgeTile> Tiles)
{
    /// <summary>Alle Kacheln, deren Manifest "native" = name hat.</summary>
    public IEnumerable<EdgeTile> Native(string name) => Tiles.Where(t => t.Manifest["native"].Str() == name);
}

/// <summary>Ein Widget und seine Kachel.</summary>
/// <param name="Bounds">Eintrag aus der Konfiguration (Edge-Pixel, mit Abstand).</param>
/// <param name="Tile">Sichtbare Kachel (Abstand abgezogen, wie in der Shell), relativ zum Edge.</param>
/// <param name="Visible">Liegt auf der sichtbaren Seite (in der Seitenuebersicht der Shell keine).</param>
internal sealed record EdgeTile(string WidgetId, JsonObject Widget, JsonObject Manifest, Rectangle Bounds, Rectangle Tile, bool Visible)
{
    /// <summary>Einstellung des Widgets oder ihr Standardwert aus dem Manifest.</summary>
    public JsonNode? Setting(string key) => ConfigStore.Setting(Widget, Manifest, key);
}
