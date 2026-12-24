namespace XeneonDeck.Integrations.Discord;

/// <summary>Das Discord-Fenster am PC: nach vorn holen, Kanal per Link oeffnen, Titel lesen.</summary>
internal static class DiscordWindow
{
    /// <summary>Sichtbares Discord-Fenster nach vorn holen; false, wenn keins da ist (nur im Tray). UI-Thread.</summary>
    public static bool Show()
    {
        try
        {
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("Discord"))
            {
                using (p)
                {
                    var h = p.MainWindowHandle;
                    if (h == IntPtr.Zero) continue;
                    if (Native.IsIconic(h)) Native.ShowWindow(h, 9);   // SW_RESTORE
                    Native.SetForegroundWindow(h);
                    return true;
                }
            }
        }
        catch (Exception ex) { Log.Write("Discord: Fenster nach vorn – " + ex.Message); }
        return false;
    }

    /// <summary>Kanal ueber den Discord-Link oeffnen (startet bzw. zeigt den Client). UI-Thread.</summary>
    public static void OpenLink(string channelId, string? guildId)
    {
        try
        {
            Native.AllowSetForegroundWindow(-1);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                $"discord://-/channels/{guildId ?? "@me"}/{channelId}") { UseShellExecute = true });
        }
        catch (Exception ex) { Log.Write("Discord: Link oeffnen – " + ex.Message); }
    }

    /// <summary>
    /// Fenstertitel zerlegen: "@Name - Discord" (Direktnachricht), "Kanal | Server - Discord" oder
    /// "Gruppenname - Discord" bzw. "Name, Name - Discord" (Gruppe; auch Seiten wie "Freunde" sehen so aus).
    /// RPC meldet nicht, was man in Discord gelesen hat; der Titel nennt aber den offenen Chat.
    /// </summary>
    public static (string? Dm, string? Group, string? Channel, string? Guild) ParseTitle(string title)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(title.Trim(), @"^(\(\d+\+?\)|•)\s*", "");   // Zaehler/Punkt vorn
        if (!t.EndsWith(" - Discord", StringComparison.Ordinal)) return (null, null, null, null);
        t = t[..^" - Discord".Length].Trim();
        if (t.StartsWith('@')) return (t[1..].Trim(), null, null, null);
        var bar = t.IndexOf(" | ", StringComparison.Ordinal);
        if (bar <= 0) return (null, t.Length > 0 ? t : null, null, null);
        return (null, null, t[..bar].Trim().TrimStart('#').Trim(), t[(bar + 3)..].Trim());
    }
}
