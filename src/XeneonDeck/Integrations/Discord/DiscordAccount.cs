using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using XeneonDeck.Config;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Discord-App (Client ID + Secret), OAuth-Tokens und gemerkte Lautstaerken. Alles verschluesselt in
/// %APPDATA%\XeneonDeck\discord.json (SecureStore).
/// </summary>
internal sealed class DiscordAccount
{
    private const string RedirectUri = "http://localhost";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static string StoreFile => Path.Combine(AppPaths.ConfigDir, "discord.json");

    private readonly object _gate;
    private readonly object _saveLock = new();   // wird auch aus Hintergrund-Tasks gespeichert

    public DiscordAccount(object gate) => _gate = gate;

    public string? ClientId { get; private set; }
    public string? AccessToken { get; private set; }
    public string? RefreshToken { get; private set; }
    private string? _clientSecret;
    private DateTime _expiresAt;
    private string? _scope;   // vom Token gewaehrte Berechtigungen (durch Leerzeichen getrennt)

    /// <summary>Im Widget gesetzte Lautstaerke/Stumm pro Person (siehe VoiceChannel). Nur unter der Sperre aendern.</summary>
    public JsonObject VoicePrefs { get; private set; } = new();

    public bool Configured => ClientId != null && RefreshToken != null;
    public bool NeedsRefresh => DateTime.UtcNow > _expiresAt - TimeSpan.FromMinutes(5);
    public bool HasScope(string s) => _scope?.Split(' ').Contains(s) == true;

    /// <summary>Neue App eintragen: prueft die Werte und vergisst die alte Anmeldung.</summary>
    public void SetClient(string clientId, string clientSecret)
    {
        ClientId = clientId.Trim();
        _clientSecret = clientSecret.Trim();
        AccessToken = RefreshToken = _scope = null;
        if (ClientId.Length == 0 || _clientSecret.Length == 0) throw new InvalidOperationException("Client ID und Client Secret eintragen.");
        if (_clientSecret == ClientId || _clientSecret.All(char.IsDigit))
            throw new InvalidOperationException("Im Feld „Client Secret“ steht die Client ID. Das Secret ist eine ca. 32-stellige Buchstaben-Zahlen-Folge (Developer Portal → OAuth2 → Client Secret → „Reset Secret“).");
        Save();
    }

    public void SignOut()
    {
        AccessToken = RefreshToken = null;
        Save();
    }

    // ------------------------------------------------------------------ OAuth

    /// <summary>Code aus AUTHORIZE gegen Tokens tauschen.</summary>
    public Task ExchangeCode(string code) => Exchange(new Dictionary<string, string>
    {
        ["grant_type"] = "authorization_code",
        ["code"] = code,
        ["redirect_uri"] = RedirectUri,
    });

    public Task Refresh()
    {
        if (RefreshToken == null) throw new InvalidOperationException("Nicht eingerichtet");
        return Exchange(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = RefreshToken,
        });
    }

    private async Task Exchange(Dictionary<string, string> form)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://discord.com/api/oauth2/token")
        {
            Content = new FormUrlEncodedContent(form),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{ClientId}:{_clientSecret}")));
        using var res = await Http.SendAsync(req);
        var j = JsonNode.Parse(await res.Content.ReadAsStringAsync()) as JsonObject;
        if (!res.IsSuccessStatusCode || j?["access_token"].Str() is not { } access)
        {
            var err = j?["error_description"].Str() ?? j?["error"].Str() ?? res.StatusCode.ToString();
            if (form["grant_type"] == "refresh_token") { RefreshToken = null; Save(); }
            if (err == "invalid_client") err = "Client ID oder Client Secret falsch (Secret evtl. neu erzeugen und erneut eintragen).";
            throw new InvalidOperationException("Discord-Anmeldung: " + err);
        }
        AccessToken = access;
        RefreshToken = j["refresh_token"].Str() ?? RefreshToken;
        _expiresAt = DateTime.UtcNow.AddSeconds(j["expires_in"].Int(604800));
        if (j["scope"].Str() is { } scope) _scope = scope;
        Save();
    }

    // ------------------------------------------------------------------ Speicher

    public void Load()
    {
        try
        {
            if (SecureStore.ReadFile(StoreFile) is not { } text || JsonNode.Parse(text) is not JsonObject o) return;
            ClientId = o["clientId"].Str();
            _clientSecret = o["clientSecret"].Str();
            AccessToken = o["accessToken"].Str();
            RefreshToken = o["refreshToken"].Str();
            _expiresAt = o["expiresAt"]?.GetValue<DateTime>() ?? DateTime.MinValue;
            _scope = o["scope"].Str();
            if (o["voicePrefs"] is JsonObject vp) VoicePrefs = (JsonObject)vp.DeepClone();
        }
        catch (Exception ex) { Log.Write("discord.json fehlerhaft: " + ex.Message); }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            var o = new JsonObject
            {
                ["clientId"] = ClientId,
                ["clientSecret"] = _clientSecret,
                ["accessToken"] = AccessToken,
                ["refreshToken"] = RefreshToken,
                ["expiresAt"] = _expiresAt,
                ["scope"] = _scope,
            };
            lock (_gate) o["voicePrefs"] = VoicePrefs.DeepClone();
            lock (_saveLock) SecureStore.WriteFile(StoreFile, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex) { Log.Write("discord.json konnte nicht gespeichert werden: " + ex.Message); }
    }
}
