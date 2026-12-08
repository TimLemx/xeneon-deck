using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations;

/// <summary>
/// Eine Host-Funktion fuer Widgets (Anmeldung, Windows-API, fremde Fenster ...).
/// TrayApp kennt die einzelnen Integrationen nicht: Sie werden in <see cref="HostIntegrations.Create"/>
/// registriert und bekommen Zustand, Widget-Bitten und Nachrichten der Einstellungen ueber diese Schnittstelle.
/// Anleitung: docs/WIDGETS.md, Abschnitt "Host integrations".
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
}

/// <summary>Was Integrationen vom Host benutzen duerfen.</summary>
internal interface IHostContext
{
    /// <summary>UI-Thread (alle Methoden hier und alle Integrations-Aufrufe laufen dort).</summary>
    SynchronizationContext Ui { get; }

    /// <summary>Nachricht an die Einstellungsseite, falls offen.</summary>
    void PostToSettings(JsonObject message);

    /// <summary>Einstellungen komplett neu schicken (z. B. nach einer Anmeldung).</summary>
    void PushStateToSettings();

    /// <summary>Einstellungsfenster nach vorne holen, falls offen.</summary>
    void ActivateSettings();

    /// <summary>Normales Fenster mit Tastatur im gemeinsamen Profil (Login bei einem Anbieter).</summary>
    void OpenWebLogin(string url, string title, string? cookieSite = null, string? cookieName = null);

    /// <summary>Kacheln fuer angedockte Fenster neu berechnen.</summary>
    void UpdateDocks();
}
