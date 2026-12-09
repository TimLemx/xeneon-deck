using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Web;
using XeneonDeck.Web;

namespace XeneonDeck.Integrations.Spotify;

/// <summary>
/// Spotify-Anmeldung (Authorization Code Flow) wie im bisherigen Setup-Skript:
/// gleicher Redirect (http://127.0.0.1:8888/callback), gleiches Code-Format "SPW1.…".
/// Eine bereits angelegte Spotify-App funktioniert also unveraendert weiter.
/// </summary>
internal static class SpotifyConnect
{
    public const int Port = 8888;
    public static readonly string RedirectUri = $"http://127.0.0.1:{Port}/callback";

    private const string Scopes = "user-read-playback-state user-modify-playback-state user-read-currently-playing " +
                                  "playlist-read-private playlist-read-collaborative user-library-read user-library-modify";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };
    private static int _running;

    public static async Task<string> ConnectAsync(string clientId, string clientSecret, CancellationToken ct)
    {
        clientId = clientId.Trim();
        clientSecret = clientSecret.Trim();
        if (clientId.Length == 0 || clientSecret.Length == 0) throw new InvalidOperationException("Client ID und Client Secret werden benötigt.");
        if (Interlocked.Exchange(ref _running, 1) == 1) throw new InvalidOperationException("Eine Anmeldung läuft bereits.");

        TcpListener? listener = null;
        try
        {
            listener = new TcpListener(IPAddress.Loopback, Port);
            try { listener.Start(); }
            catch (SocketException) { throw new InvalidOperationException($"Port {Port} ist belegt. Andere Programme darauf schließen und erneut versuchen."); }

            var state = Guid.NewGuid().ToString("N");
            var authUrl = "https://accounts.spotify.com/authorize?response_type=code" +
                          "&client_id=" + Uri.EscapeDataString(clientId) +
                          "&scope=" + Uri.EscapeDataString(Scopes) +
                          "&redirect_uri=" + Uri.EscapeDataString(RedirectUri) +
                          "&state=" + state + "&show_dialog=true";
            WebHost.OpenExternal(authUrl);

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMinutes(5));

            while (true)
            {
                using var client = await listener.AcceptTcpClientAsync(timeout.Token);
                var stream = client.GetStream();
                string? line;
                try
                {
                    using var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, leaveOpen: true);
                    var readTask = reader.ReadLineAsync(timeout.Token).AsTask();
                    if (await Task.WhenAny(readTask, Task.Delay(5000, timeout.Token)) != readTask) continue;
                    line = await readTask;
                }
                catch (IOException) { continue; }

                if (line == null || !line.StartsWith("GET ")) continue;
                var path = line.Split(' ')[1];
                var uri = new Uri($"http://127.0.0.1:{Port}{path}");
                if (uri.AbsolutePath != "/callback")
                {
                    await SendPage(stream, "404 Not Found", "Nicht gefunden", "");
                    continue;
                }

                var q = HttpUtility.ParseQueryString(uri.Query);
                if (q["state"] != state)
                {
                    await SendPage(stream, "400 Bad Request", "Fehler", "Ungültige Anfrage. Bitte die Anmeldung in Xeneon Deck neu starten.");
                    throw new InvalidOperationException("Ungültige Antwort von Spotify (state).");
                }
                if (q["error"] is { } err)
                {
                    await SendPage(stream, "400 Bad Request", "Abgebrochen", "Spotify meldet: " + WebUtility.HtmlEncode(err));
                    throw new InvalidOperationException("Anmeldung abgebrochen: " + err);
                }

                string refresh;
                try
                {
                    refresh = await ExchangeCode(clientId, clientSecret, q["code"] ?? "", timeout.Token);
                }
                catch (Exception ex)
                {
                    await SendPage(stream, "500 Internal Server Error", "Fehler",
                        "Token-Abruf fehlgeschlagen. Stimmen Client ID, Secret und die Redirect URI?");
                    throw new InvalidOperationException("Token-Abruf fehlgeschlagen: " + ex.Message);
                }

                await SendPage(stream, "200 OK", "Verbunden &#10003;",
                    "Xeneon Deck ist jetzt mit Spotify verbunden. Dieses Fenster kannst du schlie&szlig;en.");
                return BuildCode(clientId, clientSecret, refresh);
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            throw new InvalidOperationException("Zeitüberschreitung – keine Antwort von Spotify erhalten.");
        }
        finally
        {
            listener?.Stop();
            Interlocked.Exchange(ref _running, 0);
        }
    }

    private static async Task<string> ExchangeCode(string clientId, string clientSecret, string code, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://accounts.spotify.com/api/token");
        req.Headers.Authorization = new AuthenticationHeaderValue("Basic",
            Convert.ToBase64String(Encoding.UTF8.GetBytes($"{clientId}:{clientSecret}")));
        req.Content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["redirect_uri"] = RedirectUri,
        });
        using var res = await Http.SendAsync(req, ct);
        var body = await res.Content.ReadAsStringAsync(ct);
        var json = JsonNode.Parse(body) as JsonObject;
        var refresh = json?["refresh_token"]?.GetValue<string>();
        if (!res.IsSuccessStatusCode || string.IsNullOrEmpty(refresh))
            throw new InvalidOperationException(json?["error_description"]?.GetValue<string>() ?? $"HTTP {(int)res.StatusCode}");
        return refresh;
    }

    /// <summary>Gleiches Format wie spotify-setup.ps1: SPW1.&lt;base64url({c,s,r})&gt;.</summary>
    private static string BuildCode(string clientId, string clientSecret, string refresh)
    {
        var json = JsonSerializer.Serialize(new { c = clientId, s = clientSecret, r = refresh });
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        return "SPW1." + b64;
    }

    private static async Task SendPage(NetworkStream stream, string status, string title, string text)
    {
        var html = "<!DOCTYPE html><html lang=\"de\"><meta charset=\"utf-8\"><title>" + title + "</title>" +
                   "<body style=\"font-family:Segoe UI,sans-serif;background:#0d0d0f;color:#eee;display:grid;place-items:center;height:100vh;margin:0\">" +
                   "<div style=\"text-align:center;max-width:560px\"><h1 style=\"font-weight:600\">" + title + "</h1>" +
                   "<p style=\"opacity:.75;font-size:18px;line-height:1.5\">" + text + "</p></div></body></html>";
        var body = Encoding.UTF8.GetBytes(html);
        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n");
        try
        {
            await stream.WriteAsync(head);
            await stream.WriteAsync(body);
            await stream.FlushAsync();
        }
        catch (IOException) { }
    }
}
