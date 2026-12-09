using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace XeneonDeck.Web;

/// <summary>
/// Normales Fenster (mit Tastatur) im selben WebView2-Profil wie das Edge-Fenster. Nach dem Login
/// liegen die Cookies im Profil, sodass Player und Browser-Widgets auf dem Edge angemeldet sind.
/// Die Anmeldung laeuft direkt beim Anbieter, Xeneon Deck sieht keine Zugangsdaten.
/// </summary>
internal sealed class WebLoginWindow : Form
{
    private readonly WebView2 _web;
    private readonly string _url;
    private readonly string? _cookieSite, _cookieName;

    /// <param name="cookieSite">Optional: Fenster schliesst sich, sobald dieses Login-Cookie gesetzt ist.</param>
    public WebLoginWindow(Icon icon, string url, string title, string? cookieSite = null, string? cookieName = null)
    {
        _url = url;
        _cookieSite = cookieSite;
        _cookieName = cookieName;
        Text = title + " – Xeneon Deck";
        Icon = icon;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1100, 860);
        BackColor = Color.FromArgb(14, 14, 16);
        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(_web);
    }


    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            await _web.EnsureCoreWebView2Async(await WebHost.Environment);
            var core = _web.CoreWebView2;
            core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;
            // Popups (z. B. "Mit ... anmelden") im selben Fenster
            core.NewWindowRequested += (_, a) =>
            {
                a.Handled = true;
                core.Navigate(a.Uri);
            };
            // Sobald das Login-Cookie da ist und Twitch von /login weg navigiert: fertig, Fenster zu
            core.NavigationCompleted += async (_, _) =>
            {
                try
                {
                    if (_cookieSite == null || IsDisposed || core.Source.Contains("/login", StringComparison.OrdinalIgnoreCase)) return;
                    var cookies = await core.CookieManager.GetCookiesAsync(_cookieSite);
                    if (cookies.Any(c => c.Name == _cookieName && c.Value.Length > 0))
                    {
                        Log.Write("Angemeldet: " + _cookieSite);
                        Close();
                    }
                }
                catch (Exception ex) { Log.Write("Anmeldefenster: " + ex.Message); }
            };
            core.Navigate(_url);
        }
        catch (Exception ex)
        {
            Log.Write("Anmeldefenster: " + ex.Message);
        }
    }
}
