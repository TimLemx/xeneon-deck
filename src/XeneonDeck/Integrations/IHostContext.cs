using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations;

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

    /// <summary>
    /// Position und Groesse einer Kachel aendern (Edge-Pixel, ohne Abstand) und speichern,
    /// z. B. wenn die Kachel der Groesse eines angedockten Fensters folgt. Danach kommt ein neues Place.
    /// </summary>
    void MoveTile(string widgetId, Rectangle bounds);

    /// <summary>
    /// Eine Eigenschaft eines Widgets setzen (wie in den Einstellungen) und speichern, z. B. per Tastenkuerzel.
    /// Edge und Einstellungen bekommen den neuen Stand, danach kommt ein neues Place.
    /// </summary>
    void SetWidgetSetting(string widgetId, string key, JsonNode? value);
}
