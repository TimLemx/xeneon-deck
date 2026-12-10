namespace XeneonDeck.App;

/// <summary>Symbol fuer Tray und Fenster: dieselbe Datei wie das Symbol der EXE (App/XeneonDeck.ico, eingebettet).</summary>
internal static class AppIcon
{
    /// <summary>Alle Groessen; Fenster waehlen daraus selbst klein (Titelleiste) und gross (Alt+Tab).</summary>
    public static Icon Create()
    {
        using var s = typeof(AppIcon).Assembly.GetManifestResourceStream("XeneonDeck.ico")
            ?? throw new InvalidOperationException("Eingebettetes Symbol XeneonDeck.ico fehlt");
        return new Icon(s);
    }

    /// <summary>Fuer den Infobereich: die kleine Groesse passend zur Bildschirmskalierung.</summary>
    public static Icon Small(Icon all) => new(all, SystemInformation.SmallIconSize);
}
