using System.Text.Json.Nodes;
using XeneonDeck.Integrations;

namespace XeneonDeck.Integrations.Twitch;

/// <summary>Twitch-Konto (Device Code Flow). Widgets mit "auth": "twitch" bekommen den Token.</summary>
internal sealed class TwitchIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly TwitchService _twitch;

    public TwitchIntegration(IHostContext ctx)
    {
        _ctx = ctx;
        _twitch = new TwitchService(ctx.Ui);
        _twitch.Changed += () => { Changed?.Invoke(); _ctx.PushStateToSettings(); };
        _twitch.Progress += p => { p["type"] = "twitchProgress"; _ctx.PostToSettings(p); };
    }

    public string Name => "twitch";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings) => _twitch.State(includeToken: !forSettings);

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "twitchRefresh") return false;
        _ = _twitch.RefreshAsync();
        return true;
    }

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "twitchConnect": _ = Connect(message["clientId"].Str() ?? ""); return true;
            case "twitchWebLogin":
                _ctx.OpenWebLogin("https://www.twitch.tv/login", "Bei Twitch anmelden", "https://www.twitch.tv", "auth-token");
                return true;
            case "twitchCancel": _twitch.CancelConnect(); return true;
            case "twitchDisconnect": _twitch.Disconnect(); return true;
            default: return false;
        }
    }

    private async Task Connect(string clientId)
    {
        var result = new JsonObject { ["type"] = "twitchResult", ["ok"] = false };
        try
        {
            await _twitch.ConnectAsync(clientId);
            result["ok"] = true;
        }
        catch (OperationCanceledException)
        {
            result["error"] = "Abgebrochen.";
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
            Log.Write("Twitch-Anmeldung: " + ex.Message);
        }
        _ctx.PostToSettings(result);
        if (result["ok"].Bool()) _ctx.ActivateSettings();
    }

    public void Dispose() => _twitch.Dispose();
}
