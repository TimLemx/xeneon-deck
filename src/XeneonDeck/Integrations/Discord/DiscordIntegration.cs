using System.Text.Json.Nodes;
using XeneonDeck.Integrations;

namespace XeneonDeck.Integrations.Discord;

/// <summary>Discord-Client ueber lokales RPC. Widgets mit "auth": "discord".</summary>
internal sealed class DiscordIntegration : IHostIntegration
{
    private readonly IHostContext _ctx;
    private readonly DiscordService _discord;

    public DiscordIntegration(IHostContext ctx)
    {
        _ctx = ctx;
        _discord = new DiscordService(ctx.Ui);
        _discord.Changed += () => Changed?.Invoke();
    }

    public string Name => "discord";
    public event Action? Changed;

    public JsonNode StateFor(string widgetId, bool forSettings) => _discord.State();

    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "discord") return false;
        _ = _discord.Command(request);
        return true;
    }

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "discordConnect":
                _ = Connect(message["clientId"].Str() ?? "", message["clientSecret"].Str() ?? "");
                return true;
            case "discordDisconnect": _discord.Disconnect(); return true;
            default: return false;
        }
    }

    private async Task Connect(string clientId, string clientSecret)
    {
        var result = new JsonObject { ["type"] = "discordResult", ["ok"] = false };
        try
        {
            await _discord.ConnectAsync(clientId, clientSecret);
            result["ok"] = true;
        }
        catch (Exception ex)
        {
            result["error"] = ex is TimeoutException ? "Discord läuft nicht oder hat nicht geantwortet." : ex.Message;
            Log.Write("Discord-Anmeldung: " + ex.Message);
        }
        _ctx.PostToSettings(result);
        Changed?.Invoke();
    }

    public void Dispose() => _discord.Dispose();
}
