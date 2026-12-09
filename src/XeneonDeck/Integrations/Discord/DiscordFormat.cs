using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>Kleine Helfer fuer Discord-Daten: IDs, Avatare, Nachrichten.</summary>
internal static class DiscordFormat
{
    /// <summary>Discord-ID (Snowflake): nur Ziffern. Geht ungeprueft in RPC-Befehle, darum streng.</summary>
    public static bool IsId(string s) => s.Length is > 0 and < 32 && s.All(char.IsDigit);

    /// <summary>Groessere der beiden IDs (IDs sind zeitlich sortiert, aber groesser als 2^53).</summary>
    public static string MaxId(string? a, string b) =>
        a == null || (ulong.TryParse(b, out var bv) && ulong.TryParse(a, out var av) && bv > av) ? b : a;

    public static string? Avatar(JsonObject u)
    {
        var id = u["id"].Str();
        var av = u["avatar"].Str();
        if (id == null) return null;
        if (av != null) return $"https://cdn.discordapp.com/avatars/{id}/{av}.png?size=128";
        // Standard-Avatar
        var idx = ulong.TryParse(id, out var n) ? (n >> 22) % 6 : 0;
        return $"https://cdn.discordapp.com/embed/avatars/{idx}.png";
    }

    /// <summary>Anzeigename: Spitzname im Server, sonst globaler Name, sonst Benutzername.</summary>
    public static string? Name(JsonObject? user, string? nick = null) =>
        nick ?? user?["global_name"].Str() ?? user?["username"].Str();

    /// <summary>Nachricht einer blockierten Person (Discord klappt sie zu).</summary>
    public static bool IsBlocked(JsonObject m) => m["blocked"].Bool();

    public static bool MentionsMe(JsonObject m, string? me) =>
        m["mention_everyone"].Bool()
        || me != null && (m["mentions"] as JsonArray ?? []).OfType<JsonObject>().Any(u => u["id"].Str() == me);
}
