using System.Text.Json.Nodes;
using XeneonDeck.Integrations;

namespace XeneonDeck.Integrations.Calendar;

/// <summary>
/// Kalender (Widgets mit "host": "calendar"): Konten verwalten die Einstellungen (Eigenschaft vom Typ "calendar"),
/// Widgets bekommen nur Termine. Details: <see cref="CalendarService"/>.
/// </summary>
internal sealed class CalendarIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly CalendarService _service;

    public CalendarIntegration(IHostContext ctx)
    {
        _ctx = ctx;
        _service = new CalendarService();
        _service.Changed += () => Changed?.Invoke();
    }

    public string Name => "calendar";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings) => forSettings ? _service.SettingsState() : _service.WidgetState();

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "calendarRefresh") return false;
        _service.Refresh(force: request["force"].Bool());
        return true;
    }

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "calendarAdd": _ = Add(message); return true;
            case "calendarRemove": _service.Remove(message["account"].Str() ?? ""); return true;
            case "calendarRefresh": _service.Refresh(force: true); return true;
            default: return false;
        }
    }

    private async Task Add(JsonObject msg)
    {
        var result = new JsonObject { ["type"] = "calendarResult", ["ok"] = false };
        try
        {
            var acc = await _service.AddAsync(msg["kind"].Str() ?? "", msg["name"].Str() ?? "",
                msg["url"].Str() ?? "", msg["user"].Str() ?? "", msg["password"].Str() ?? "");
            result["ok"] = true;
            result["text"] = $"„{acc.Name}“ verbunden, {acc.Calendars.Count} Kalender.";
        }
        catch (CalendarException ex)
        {
            result["error"] = ex.Message;
        }
        catch (Exception ex)
        {
            result["error"] = "Verbindung fehlgeschlagen: " + ex.Message;
            Log.Write("Kalender hinzufuegen: " + ex);
        }
        _ctx.PostToSettings(result);
    }

    public void Dispose() => _service.Dispose();
}
