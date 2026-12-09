using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using XeneonDeck.Config;
using XeneonDeck.Web;

namespace XeneonDeck.Integrations.Twitch;

/// <summary>
/// Twitch-Anmeldung per "Device Code Grant Flow" (oeffentliche App, kein Client Secret noetig):
/// Code im Browser bestaetigen -> Access- und Refresh-Token. Der Token wird automatisch erneuert
/// und an Twitch-Widgets weitergereicht, die damit direkt die Helix-API abfragen.
/// </summary>
internal sealed class TwitchService : IDisposable
{
    private const string Scopes = "user:read:follows";
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static string StoreFile => Path.Combine(AppPaths.ConfigDir, "twitch.json");

    private readonly SynchronizationContext _ui;
    private readonly System.Windows.Forms.Timer _timer;
    private CancellationTokenSource? _connectCts;
    private Task<bool>? _refreshing;

    private string? _clientId, _accessToken, _refreshToken, _userId, _login;
    private DateTime _expiresAt;

    /// <summary>Anmeldestatus oder Token hat sich geaendert.</summary>
    public event Action? Changed;

    /// <summary>Waehrend der Anmeldung: Code, den der Nutzer bestaetigen muss.</summary>
    public event Action<JsonObject>? Progress;

    public TwitchService(SynchronizationContext ui)
    {
        _ui = ui;
        Load();
        _timer = new System.Windows.Forms.Timer { Interval = 60_000 };
        _timer.Tick += async (_, _) =>
        {
            if (_refreshToken != null && DateTime.UtcNow > _expiresAt - TimeSpan.FromMinutes(10)) await RefreshAsync();
        };
        _timer.Start();
        if (_refreshToken != null && DateTime.UtcNow > _expiresAt - TimeSpan.FromMinutes(10)) _ = RefreshAsync();
    }

    public bool Connected => _accessToken != null && _userId != null;

    /// <summary>Was Widgets und Einstellungen sehen (Access-Token nur fuer die lokalen Widgets).</summary>
    public JsonObject State(bool includeToken) => Connected
        ? new JsonObject
        {
            ["connected"] = true,
            ["clientId"] = _clientId,
            ["login"] = _login,
            ["userId"] = _userId,
            ["token"] = includeToken ? _accessToken : null,
        }
        : new JsonObject { ["connected"] = false, ["clientId"] = _clientId };

    // ------------------------------------------------------------------ Anmeldung

    public async Task ConnectAsync(string clientId)
    {
        clientId = clientId.Trim();
        if (clientId.Length == 0) throw new InvalidOperationException("Client ID fehlt.");
        _connectCts?.Cancel();
        var cts = _connectCts = new CancellationTokenSource(TimeSpan.FromMinutes(15));

        var device = await PostForm("https://id.twitch.tv/oauth2/device", new()
        {
            ["client_id"] = clientId,
            ["scopes"] = Scopes,
        }, cts.Token);
        if (device.Status != 200)
            throw new InvalidOperationException(Message(device.Json) ?? "Twitch hat die Anmeldung abgelehnt. Ist die App als „Öffentlich“ (Public) angelegt?");

        var deviceCode = device.Json?["device_code"]?.GetValue<string>() ?? "";
        var userCode = device.Json?["user_code"]?.GetValue<string>() ?? "";
        var uri = device.Json?["verification_uri"]?.GetValue<string>() ?? "https://www.twitch.tv/activate";
        var interval = Math.Max(2, device.Json?["interval"]?.GetValue<int>() ?? 5);

        Progress?.Invoke(new JsonObject { ["userCode"] = userCode, ["uri"] = uri });
        WebHost.OpenExternal(uri);

        while (true)
        {
            await Task.Delay(TimeSpan.FromSeconds(interval), cts.Token);
            var tok = await PostForm("https://id.twitch.tv/oauth2/token", new()
            {
                ["client_id"] = clientId,
                ["scopes"] = Scopes,
                ["device_code"] = deviceCode,
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:device_code",
            }, cts.Token);

            if (tok.Status == 200)
            {
                _clientId = clientId;
                await ApplyToken(tok.Json!, cts.Token);
                return;
            }
            var msg = Message(tok.Json) ?? "";
            if (msg.Contains("authorization_pending", StringComparison.OrdinalIgnoreCase)) continue;
            if (msg.Contains("slow_down", StringComparison.OrdinalIgnoreCase)) { interval += 2; continue; }
            throw new InvalidOperationException(msg.Length > 0 ? "Twitch: " + msg : "Anmeldung fehlgeschlagen.");
        }
    }

    public void CancelConnect() => _connectCts?.Cancel();

    public void Disconnect()
    {
        _accessToken = _refreshToken = _userId = _login = null;
        Save();
        Changed?.Invoke();
    }

    // ------------------------------------------------------------------ Token

    /// <summary>Erneuert den Token (auch auf Wunsch eines Widgets nach HTTP 401).</summary>
    public Task<bool> RefreshAsync()
    {
        if (_refreshing != null) return _refreshing;
        _refreshing = DoRefresh();
        _refreshing.ContinueWith(_ => _ui.Post(__ => _refreshing = null, null));
        return _refreshing;
    }

    private async Task<bool> DoRefresh()
    {
        if (_refreshToken == null || _clientId == null) return false;
        try
        {
            var res = await PostForm("https://id.twitch.tv/oauth2/token", new()
            {
                ["client_id"] = _clientId,
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = _refreshToken,
            }, CancellationToken.None);
            if (res.Status == 200)
            {
                await ApplyToken(res.Json!, CancellationToken.None);
                return true;
            }
            if (res.Status is 400 or 401)
            {
                Log.Write("Twitch: Anmeldung abgelaufen – " + Message(res.Json));
                _ui.Post(_ => Disconnect(), null);
            }
        }
        catch (Exception ex)
        {
            Log.Write("Twitch: Token-Erneuerung fehlgeschlagen – " + ex.Message);
        }
        return false;
    }

    private async Task ApplyToken(JsonObject tok, CancellationToken ct)
    {
        var access = tok["access_token"]?.GetValue<string>() ?? throw new InvalidOperationException("Kein Token erhalten.");
        var refresh = tok["refresh_token"]?.GetValue<string>();
        var expires = tok["expires_in"]?.GetValue<int>() ?? 3600;

        // Wer ist angemeldet?
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://id.twitch.tv/oauth2/validate");
        req.Headers.Authorization = new AuthenticationHeaderValue("OAuth", access);
        using var res = await Http.SendAsync(req, ct);
        var info = JsonNode.Parse(await res.Content.ReadAsStringAsync(ct)) as JsonObject;
        if (!res.IsSuccessStatusCode || info == null) throw new InvalidOperationException("Token ungültig.");

        _ui.Post(_ =>
        {
            _accessToken = access;
            if (!string.IsNullOrEmpty(refresh)) _refreshToken = refresh;
            _expiresAt = DateTime.UtcNow.AddSeconds(expires);
            _userId = info["user_id"]?.GetValue<string>();
            _login = info["login"]?.GetValue<string>();
            Save();
            Changed?.Invoke();
        }, null);
    }

    // ------------------------------------------------------------------ Speicher

    private void Load()
    {
        try
        {
            if (SecureStore.ReadFile(StoreFile) is not { } text || JsonNode.Parse(text) is not JsonObject o) return;
            _clientId = o["clientId"]?.GetValue<string>();
            _accessToken = o["accessToken"]?.GetValue<string>();
            _refreshToken = o["refreshToken"]?.GetValue<string>();
            _userId = o["userId"]?.GetValue<string>();
            _login = o["login"]?.GetValue<string>();
            _expiresAt = o["expiresAt"]?.GetValue<DateTime>() ?? DateTime.MinValue;
        }
        catch (Exception ex)
        {
            Log.Write("twitch.json fehlerhaft: " + ex.Message);
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.ConfigDir);
            var o = new JsonObject
            {
                ["clientId"] = _clientId,
                ["accessToken"] = _accessToken,
                ["refreshToken"] = _refreshToken,
                ["userId"] = _userId,
                ["login"] = _login,
                ["expiresAt"] = _expiresAt,
            };
            SecureStore.WriteFile(StoreFile, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception ex)
        {
            Log.Write("twitch.json konnte nicht gespeichert werden: " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ HTTP

    private static async Task<(int Status, JsonObject? Json)> PostForm(string url, Dictionary<string, string> form, CancellationToken ct)
    {
        using var res = await Http.PostAsync(url, new FormUrlEncodedContent(form), ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        JsonObject? json = null;
        try { json = JsonNode.Parse(body) as JsonObject; } catch { }
        return ((int)res.StatusCode, json);
    }

    private static string? Message(JsonObject? j) =>
        j?["message"]?.ToString() ?? j?["error_description"]?.ToString() ?? j?["error"]?.ToString();

    public void Dispose()
    {
        _timer.Dispose();
        _connectCts?.Cancel();
    }
}
