using System.Text.Json.Nodes;
using XeneonDeck.Config;
using XeneonDeck.Edge;
using XeneonDeck.Integrations;
using XeneonDeck.Update;
using XeneonDeck.Web;
using XeneonDeck.Widgets;

namespace XeneonDeck.App;

/// <summary>
/// Baut die Nachrichten mit dem Host-Zustand: "config" fuer die Shell, "state" und "status" fuer die Einstellungen,
/// "native" (Zustand der Integrationen je Widget) fuer beide. Aufbau: docs/ARCHITECTURE.md, Abschnitt "Messages".
/// </summary>
internal sealed class HostState(ConfigStore config, EdgeDisplay edge, IReadOnlyList<IHostIntegration> integrations, UpdateService update)
{
    /// <summary>Alles, was die Shell zum Aufbauen braucht.</summary>
    public JsonObject ForEdge() => new()
    {
        ["type"] = "config",
        ["config"] = config.Root.DeepClone(),
        ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
        ["canvas"] = Canvas(),
        ["wallpaper"] = edge.Wallpaper?.DeepClone(),
        ["native"] = Native(forSettings: false),
    };

    /// <summary>Vollstaendiger Zustand fuer die Einstellungen (beim Oeffnen und nach Aenderungen des Hosts).</summary>
    public JsonObject ForSettings()
    {
        var info = new JsonObject();
        foreach (var i in integrations) i.AddSettingsInfo(info);
        return new JsonObject
        {
            ["type"] = "state",
            ["config"] = config.Root.DeepClone(),
            ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
            ["canvas"] = Canvas(),
            ["screens"] = EdgeDisplay.ScreensJson(),
            ["edgeScreen"] = edge.Screen?.DeviceName,
            ["mouseHotkeyTaken"] = edge.MouseHotkeyTaken,
            ["autostart"] = SystemTweaks.Autostart,
            ["taskbarAllDisplays"] = SystemTweaks.TaskbarOnAllDisplays,
            ["devMode"] = AppStatus.DevMode,
            ["extensions"] = new JsonArray(WebHost.Extensions.Select(e => (JsonNode)new JsonObject
            {
                ["id"] = e.Id, ["name"] = e.Name, ["hasOptions"] = e.Options != null,
            }).ToArray()),
            ["version"] = UpdateService.CurrentText,
            ["update"] = update.Status(),
            ["integrations"] = info,
            ["native"] = Native(forSettings: true),
            ["widgetFolder"] = WidgetCatalog.UserDir,
            ["userWidgets"] = new JsonArray(WidgetCatalog.UserTypes.Order().Select(t => (JsonNode)t).ToArray()),
            ["widgetProblems"] = new JsonArray(WidgetCatalog.Problems.Select(p => (JsonNode)new JsonObject
            {
                ["folder"] = p.Folder, ["name"] = Path.GetFileName(p.Folder), ["reason"] = p.Reason, ["user"] = p.User,
            }).ToArray()),
        };
    }

    /// <summary>Nur Bildschirm-Status (ohne Konfiguration), damit laufende Eingaben in den Einstellungen nicht gestoert werden.</summary>
    public JsonObject StatusForSettings() => new()
    {
        ["type"] = "status",
        ["screens"] = EdgeDisplay.ScreensJson(),
        ["edgeScreen"] = edge.Screen?.DeviceName,
        ["canvas"] = Canvas(),
        ["blockMouse"] = config.BlockMouse,
        ["mouseHotkeyTaken"] = edge.MouseHotkeyTaken,
        ["native"] = Native(forSettings: true),
    };

    /// <summary>
    /// Zustand vom Host je Widget-Id (kommt im Widget per Deck.onHost an). Welches Widget was bekommt,
    /// entscheidet sein Manifest: "auth", "native" bzw. "host" = Name einer Integration -> data[Name].
    /// Die Einstellungen (forSettings) bekommen keine Tokens. Bewusst ohne Standardwert, damit es jeder Aufruf entscheidet.
    /// </summary>
    public JsonObject Native(bool forSettings)
    {
        var o = new JsonObject();
        var manifests = WidgetCatalog.Manifests;
        foreach (var w in config.Widgets)
        {
            if (w["id"].Str() is not { } id || manifests[w["type"].Str() ?? ""] is not JsonObject m) continue;
            var entry = new JsonObject();
            foreach (var name in new[] { m["auth"].Str(), m["native"].Str(), m["host"].Str() })
            {
                if (name != null && integrations.FirstOrDefault(i => i.Name == name)?.StateFor(id, forSettings) is { } state)
                    entry[name] = state;
            }
            if (entry.Count > 0) o[id] = entry;
        }
        return o;
    }

    private JsonObject Canvas() => new() { ["width"] = edge.Canvas.Width, ["height"] = edge.Canvas.Height };
}
