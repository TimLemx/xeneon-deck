using System.Text.Json.Nodes;

namespace XeneonDeck.Core;

/// <summary>
/// Werte aus JSON lesen, ohne Ausnahme bei fehlendem Feld oder falschem Typ.
/// Einzige Stelle fuer dieses Muster: nicht in einzelnen Klassen nachbauen.
/// </summary>
internal static class Json
{
    /// <summary>Zeichenkette oder null.</summary>
    public static string? Str(this JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    public static bool Bool(this JsonNode? n, bool fallback = false) =>
        n is JsonValue v && v.TryGetValue<bool>(out var b) ? b : fallback;

    /// <summary>Zahl (auch mit Nachkommastellen) als Fliesskommazahl.</summary>
    public static double Num(this JsonNode? n, double fallback = 0)
    {
        if (n is not JsonValue v) return fallback;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return l;
        return fallback;
    }

    /// <summary>Zahl, auf eine ganze Zahl gerundet.</summary>
    public static int Int(this JsonNode? n, int fallback = 0)
    {
        var d = n.Num(double.NaN);
        return double.IsFinite(d) ? (int)Math.Clamp(Math.Round(d), int.MinValue, int.MaxValue) : fallback;
    }

    /// <summary>Rechteck aus { x, y, w, h }; Empty, wenn n kein Objekt ist.</summary>
    public static Rectangle Rect(this JsonNode? n) => n is JsonObject o
        ? new Rectangle(o["x"].Int(), o["y"].Int(), o["w"].Int(), o["h"].Int())
        : Rectangle.Empty;
}
