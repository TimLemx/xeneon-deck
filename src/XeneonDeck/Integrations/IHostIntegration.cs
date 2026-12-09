using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations;

/// <summary>
/// Eine Host-Funktion fuer Widgets (Anmeldung, Windows-API, fremde Fenster ...).
/// TrayApp kennt die einzelnen Integrationen nicht: Sie werden in <see cref="HostIntegrations.Create"/>
/// registriert und bekommen Zustand, Widget-Bitten, Nachrichten der Einstellungen und die Lage der Kacheln
/// ueber diese Schnittstelle. Anleitung: docs/WIDGETS.md, Abschnitt "Host integrations".
/// </summary>
internal interface IHostIntegration : IDisposable
{
    /// <summary>
    /// Wert von "auth", "native" oder "host" im widget.json, fuer den die Integration zustaendig ist
    /// (z. B. "twitch"). Der Zustand steht im Widget unter Deck.onHost(d => d[Name]).
    /// null = liefert keinen Zustand (z. B. nur eine Anmeldung in den Einstellungen).
    /// </summary>
    string? Name { get; }

    /// <summary>Zustand hat sich geaendert; der Host schickt ihn gebuendelt an Edge und Einstellungen.</summary>
    event Action? Changed;

    /// <summary>
    /// Zustand fuer ein Widget mit passendem Manifest. forSettings = fuer die Einstellungsseite:
    /// dann keine Tokens oder Geheimnisse mitschicken. null = nichts.
    /// </summary>
    JsonNode? StateFor(string widgetId, bool forSettings);

    /// <summary>Deck.request({ type, ... }) eines Widgets. true = erledigt.</summary>
    bool HandleWidgetRequest(string widgetId, string type, JsonObject request) => false;

    /// <summary>Nachricht der Einstellungsseite (z. B. "twitchConnect"). true = erledigt.</summary>
    bool HandleSettingsMessage(string type, JsonObject message) => false;

    /// <summary>Einstellungsfenster wurde geschlossen: laufende Anmeldungen abbrechen.</summary>
    void SettingsClosed() { }

    /// <summary>
    /// Lage der Kacheln hat sich geaendert (Konfiguration, Seite, Bildschirm). Fuer Integrationen mit "native",
    /// die fremde Fenster in ihre Kacheln setzen. null = kein Edge gefunden.
    /// </summary>
    void Place(EdgeLayout? layout) { }

    /// <summary>
    /// Bereiche in Bildschirmpixeln, die Beruehrungen selbst schlucken (angedockte Fenster).
    /// Dort erkennt der Host Wischgesten systemweit (RawTouch).
    /// </summary>
    IEnumerable<Rectangle> SwipeZones => [];

    /// <summary>
    /// Feste Angaben fuer die Einstellungsseite, unabhaengig von einem Widget (z. B. die Redirect-URI fuer die
    /// Spotify-App). Kommen dort als state.integrations[Schluessel] an, ohne Tokens.
    /// </summary>
    void AddSettingsInfo(JsonObject info) { }
}
