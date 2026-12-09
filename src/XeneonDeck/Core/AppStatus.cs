namespace XeneonDeck.Core;

/// <summary>Zustand des laufenden Programms, den auch Fenster und WebView2 kennen muessen (gesetzt von TrayApp).</summary>
internal static class AppStatus
{
    /// <summary>Web-Dateien kommen aus dem Quellordner: Live-Neuladen, Kontextmenues und Entwicklertools an.</summary>
    public static bool DevMode { get; set; }

    /// <summary>Das Programm wird beendet: Fenster duerfen sich jetzt schliessen.</summary>
    public static bool Exiting { get; set; }
}
