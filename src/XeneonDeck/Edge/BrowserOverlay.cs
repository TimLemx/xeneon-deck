using System.Drawing.Drawing2D;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using XeneonDeck.Web;

namespace XeneonDeck.Edge;

/// <summary>
/// Eigenes Browserfenster ueber einer Widget-Kachel (z. B. YouTube). Seiten wie youtube.com
/// verbieten das Einbetten im iframe – als eigenes WebView2 laufen sie normal, mit Touch und Login.
/// Gleiches Profil wie der Rest: Anmeldungen aus dem Login-Fenster gelten hier.
/// </summary>
internal sealed class BrowserOverlay : IDisposable
{
    // Android-Kennung mit derselben Chromium-Version wie WebView2 (passt zu den Client Hints)
    private static string _mobileUa =
        "Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Mobile Safari/537.36";
    private string MobileUa => _mobileUa;
    private string _desktopUa = "", _chromeMajor = "140";

    /// <summary>
    /// Vollstaendige, in sich stimmige Kennung: User-Agent UND Client Hints (sec-ch-ua-platform,
    /// -mobile, navigator.userAgentData). Nur den User-Agent zu aendern, liefert Seiten wie YouTube
    /// widerspruechliche Angaben ("Android" vs. "Windows") – das endet dort in Fehlermeldungen.
    /// </summary>
    private async Task ApplyIdentity(CoreWebView2 core)
    {
        try
        {
            var v = _chromeMajor;
            var brands = $"[{{\"brand\":\"Chromium\",\"version\":\"{v}\"}},{{\"brand\":\"Google Chrome\",\"version\":\"{v}\"}},{{\"brand\":\"Not.A/Brand\",\"version\":\"99\"}}]";
            var full = $"[{{\"brand\":\"Chromium\",\"version\":\"{v}.0.0.0\"}},{{\"brand\":\"Google Chrome\",\"version\":\"{v}.0.0.0\"}},{{\"brand\":\"Not.A/Brand\",\"version\":\"99.0.0.0\"}}]";
            string json = _mobile
                ? "{\"userAgent\":" + System.Text.Json.JsonSerializer.Serialize(MobileUa) + ",\"platform\":\"Linux armv8l\",\"acceptLanguage\":\"de-DE,de\"," +
                  "\"userAgentMetadata\":{\"brands\":" + brands + ",\"fullVersionList\":" + full + ",\"fullVersion\":\"" + v + ".0.0.0\"," +
                  "\"platform\":\"Android\",\"platformVersion\":\"14.0.0\",\"architecture\":\"\",\"model\":\"Pixel 8\",\"mobile\":true,\"bitness\":\"\",\"wow64\":false}}"
                : "{\"userAgent\":" + System.Text.Json.JsonSerializer.Serialize(_desktopUa) + "}";
            await core.CallDevToolsProtocolMethodAsync("Emulation.setUserAgentOverride", json);
        }
        catch (Exception ex)
        {
            Log.Write("Browser-Widget: Kennung nicht gesetzt – " + ex.Message);
        }
    }

    private readonly WebView2 _view;
    private readonly Control _host;
    private bool _ready;
    private string _url = "";
    private bool _mobile;
    private double _zoom = 1, _dpiScale = 1;
    private Rectangle _rect, _tile;
    private int _radius;
    private bool _visible, _fullscreen;

    public BrowserOverlay(Control host)
    {
        _host = host;
        _view = new WebView2 { DefaultBackgroundColor = Color.Black, Visible = false };
        host.Controls.Add(_view);
        _view.BringToFront();
    }

    public async Task InitAsync()
    {
        await _view.EnsureCoreWebView2Async(await WebHost.Environment);
        var core = _view.CoreWebView2;
        await WebHost.LoadExtensions(core.Profile);
        core.Profile.PreferredTrackingPreventionLevel = CoreWebView2TrackingPreventionLevel.None;
        var s = core.Settings;
        s.IsStatusBarEnabled = false;
        s.IsZoomControlEnabled = false;
        s.IsPinchZoomEnabled = false;
        s.IsSwipeNavigationEnabled = false;
        s.AreBrowserAcceleratorKeysEnabled = false;
        s.AreDefaultContextMenusEnabled = AppStatus.DevMode;
        s.IsGeneralAutofillEnabled = false;
        s.IsPasswordAutosaveEnabled = false;
        var m = System.Text.RegularExpressions.Regex.Match(s.UserAgent, @"Chrome/([0-9]+)");
        if (m.Success) _mobileUa = $"Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/{m.Groups[1].Value}.0.0.0 Mobile Safari/537.36";
        _desktopUa = s.UserAgent;
        if (m.Success) _chromeMajor = m.Groups[1].Value;
        if (_mobile) s.UserAgent = MobileUa;
        await ApplyIdentity(core);
        // Vollbild (z. B. Video): die ganze Kachel nutzen, Leiste verdecken
        core.ContainsFullScreenElementChanged += (_, _) =>
        {
            _fullscreen = core.ContainsFullScreenElement;
            ApplyZoom();
            Layout();
        };
        // Lautstaerke von aussen steuerbar machen (m.youtube.com hat keinen Regler) und
        // fuer jedes neue Video wieder anwenden.
        await core.AddScriptToExecuteOnDocumentCreatedAsync(VolumeScript);
        // Neue Fenster (target=_blank) in derselben Ansicht oeffnen
        core.NewWindowRequested += (_, e) => { e.Handled = true; core.Navigate(e.Uri); };
        core.ProcessFailed += (_, e) =>
        {
            Log.Write($"Browser-Widget abgestuerzt: {e.ProcessFailedKind}");
            try { core.Reload(); } catch { }
        };
        if (AppStatus.DevMode)
        {
            bool logged = false;
            core.NavigationCompleted += async (_, _) =>
            {
                if (logged) return;
                logged = true;
                try
                {
                    var r = await core.ExecuteScriptAsync("JSON.stringify([navigator.userAgentData && navigator.userAgentData.platform, navigator.userAgentData && navigator.userAgentData.mobile, navigator.platform])");
                    Log.Write("Browser-Widget Kennung: " + r);
                    // Kopierschutz (DRM) fuer Streamingdienste pruefen
                    await core.ExecuteScriptAsync("window.__xdDrm='?';Promise.all(['com.widevine.alpha','com.microsoft.playready.recommendation','com.microsoft.playready'].map(function(k){return navigator.requestMediaKeySystemAccess(k,[{initDataTypes:['cenc'],videoCapabilities:[{contentType:'video/mp4; codecs=\"avc1.42E01E\"'}]}]).then(function(){return k+'=ja'},function(){return k+'=nein'})})).then(function(a){window.__xdDrm=a.join(', ')})");
                    await Task.Delay(1500);
                    Log.Write("Browser-Widget DRM: " + await core.ExecuteScriptAsync("window.__xdDrm"));
                }
                catch { }
            };
        }
        _ready = true;
        ApplyZoom();
        if (_url.Length > 0) core.Navigate(_url);
    }

    /// <summary>Startseite/Modus; laedt neu, wenn sich etwas geaendert hat.</summary>
    public void Configure(string url, bool mobile, double zoom)
    {
        bool uaChanged = mobile != _mobile;
        bool urlChanged = url != _url;
        _url = url;
        _mobile = mobile;
        _zoom = zoom;
        if (!_ready) return;
        ApplyZoom();
        var core = _view.CoreWebView2;
        if (uaChanged)
        {
            core.Settings.UserAgent = mobile ? MobileUa : _desktopUa;
            _ = ApplyIdentity(core).ContinueWith(_ => _view.BeginInvoke(() => core.Navigate(url)));
            return;
        }
        if (urlChanged) core.Navigate(url);
    }

    public void SetDpiScale(double scale)
    {
        _dpiScale = scale;
        ApplyZoom();
    }

    private void ApplyZoom()
    {
        try { if (_ready) _view.ZoomFactor = (_fullscreen ? 1 : _zoom) * _dpiScale; } catch { }
    }

    /// <summary>Position in Fensterpixeln: Inhaltsbereich unter der Leiste und ganze Kachel (fuer Vollbild).</summary>
    public void Place(Rectangle rect, Rectangle tile, bool visible, int radius)
    {
        _rect = rect;
        _tile = tile.IsEmpty ? rect : tile;
        _radius = radius;
        _visible = visible && !rect.IsEmpty;
        Layout();
    }

    private Rectangle _applied;
    private bool _appliedFull;

    private void Layout()
    {
        var r = _fullscreen ? _tile : _rect;
        if (r != _applied || _fullscreen != _appliedFull)
        {
            _applied = r;
            _appliedFull = _fullscreen;
            _view.Bounds = r;
            ApplyCorners(r, roundTop: _fullscreen || _tile == _rect);
        }
        if (_view.Visible != _visible) _view.Visible = _visible;
        if (_visible) _view.BringToFront();
    }

    private void ApplyCorners(Rectangle rect, bool roundTop)
    {
        if (rect.Width <= 0 || rect.Height <= 0) return;
        int r = Math.Min(_radius, Math.Min(rect.Width, rect.Height) / 2);
        if (r <= 0) { _view.Region = null; return; }
        var p = new GraphicsPath();
        int w = rect.Width, h = rect.Height, d = r * 2;
        if (roundTop) { p.AddArc(0, 0, d, d, 180, 90); p.AddArc(w - d, 0, d, d, 270, 90); }
        else { p.AddLine(0, 0, w, 0); }
        p.AddLine(w, roundTop ? r : 0, w, h - r);
        p.AddArc(w - d, h - d, d, d, 0, 90);
        p.AddLine(w - r, h, r, h);
        p.AddArc(0, h - d, d, d, 90, 90);
        p.CloseFigure();
        _view.Region = new Region(p);
    }

    public void Command(string action)
    {
        if (!_ready) return;
        var core = _view.CoreWebView2;
        try
        {
            switch (action)
            {
                case "back": if (core.CanGoBack) core.GoBack(); break;
                case "forward": if (core.CanGoForward) core.GoForward(); break;
                case "reload": core.Reload(); break;
                case "home": core.Navigate(_url); break;
                case var a when a.StartsWith("volume:", StringComparison.Ordinal):
                    if (double.TryParse(a[7..], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
                        _ = core.ExecuteScriptAsync("window.__xdSetVolume && window.__xdSetVolume(" +
                            Math.Clamp(v, 0, 1).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture) + ")");
                    break;
                default:
                    if (action.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                        action.StartsWith("http://", StringComparison.OrdinalIgnoreCase)) core.Navigate(action);
                    break;
            }
        }
        catch (Exception ex)
        {
            Log.Write("Browser-Widget: " + ex.Message);
        }
    }

    private const string VolumeScript = """
        (function () {
          function saved() { var v = parseFloat(localStorage.getItem('xd-volume')); return isNaN(v) ? null : v; }
          function apply(el) { var v = saved(); if (v === null || !el || el.tagName !== 'VIDEO') return; el.volume = v; el.muted = v === 0; }
          ['loadedmetadata', 'play', 'playing'].forEach(function (t) {
            document.addEventListener(t, function (e) { apply(e.target); }, true);
          });
          window.__xdSetVolume = function (v) {
            localStorage.setItem('xd-volume', String(v));
            document.querySelectorAll('video').forEach(apply);
            return v;
          };
        })();
        """;

    public void Dispose()
    {
        _host.Controls.Remove(_view);
        _view.Dispose();
    }
}
