using System.Text.Json.Nodes;
using XeneonDeck.Integrations;
using XeneonDeck.Web;

namespace XeneonDeck.Integrations.Spotify;

/// <summary>
/// Spotify-Anmeldung (Authorization Code Flow). Liefert nur den Verbindungscode an die Einstellungen;
/// der landet in den Widget-Einstellungen (Eigenschaft vom Typ "spotify"), das Widget spricht selbst mit Spotify.
/// </summary>
internal sealed class SpotifyIntegration(IHostContext ctx) : IHostIntegration
{
    private CancellationTokenSource? _cts;

    public string? Name => null;
    public event Action? Changed { add { } remove { } }

    public JsonNode? StateFor(string widgetId, bool forSettings) => null;

    /// <summary>Deck.request({ type: 'spotifyOpen', kind: 'artist', id }) – Seite in der Spotify-App oeffnen.</summary>
    public bool HandleWidgetRequest(string widgetId, string type, JsonObject request)
    {
        if (type != "spotifyOpen") return false;
        var kind = request["kind"].Str();
        var id = request["id"].Str();
        if (OpenUri(kind, id) is not { } uri)
        {
            Log.Write($"Widget {widgetId}: ungueltige Spotify-Seite");
            return true;
        }
        try
        {
            // Die Bitte kommt direkt nach dem Antippen: Spotify darf nach vorn kommen.
            Native.AllowSetForegroundWindow(-1);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            // Keine Spotify-App installiert: Webplayer im Standardbrowser
            Log.Write("Spotify-App nicht geoeffnet, nehme den Browser: " + ex.Message);
            WebHost.OpenExternal($"https://open.spotify.com/{kind}/{id}");
        }
        return true;
    }

    /// <summary>spotify:-Link nur fuer bekannte Arten und echte Spotify-IDs (22 Zeichen Base62), sonst null.</summary>
    internal static string? OpenUri(string? kind, string? id) =>
        kind is "artist" or "show" && id is { Length: 22 } && id.All(char.IsAsciiLetterOrDigit) ? $"spotify:{kind}:{id}" : null;

    public bool HandleSettingsMessage(string type, JsonObject message)
    {
        switch (type)
        {
            case "spotifyConnect": _ = Connect(message); return true;
            case "spotifyCancel": _cts?.Cancel(); return true;
            default: return false;
        }
    }

    public void SettingsClosed() => _cts?.Cancel();

    /// <summary>Redirect-URI, die man in der eigenen Spotify-App eintragen muss.</summary>
    public void AddSettingsInfo(JsonObject info) => info["spotify"] = new JsonObject { ["redirectUri"] = SpotifyConnect.RedirectUri };

    private async Task Connect(JsonObject msg)
    {
        _cts?.Cancel();
        _cts = new CancellationTokenSource();
        var result = new JsonObject { ["type"] = "spotifyResult", ["widgetId"] = msg["widgetId"].Str() ?? "", ["ok"] = false };
        try
        {
            result["code"] = await SpotifyConnect.ConnectAsync(msg["clientId"].Str() ?? "", msg["clientSecret"].Str() ?? "", _cts.Token);
            result["ok"] = true;
        }
        catch (OperationCanceledException)
        {
            result["error"] = "Abgebrochen.";
        }
        catch (Exception ex)
        {
            result["error"] = ex.Message;
            Log.Write("Spotify-Anmeldung: " + ex.Message);
        }
        ctx.PostToSettings(result);
        if (result["ok"].Bool()) ctx.ActivateSettings();
    }

    public void Dispose() => _cts?.Cancel();
}
