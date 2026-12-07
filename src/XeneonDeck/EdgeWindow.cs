using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.WinForms;
using static XeneonDeck.Native;

namespace XeneonDeck;

/// <summary>
/// Randloses Vollbildfenster auf dem Xeneon Edge. Es nimmt nie den Fokus,
/// damit Spiele und Programme auf dem Hauptmonitor beim Antippen aktiv bleiben.
/// </summary>
internal sealed class EdgeWindow : Form
{
    private readonly WebView2 _web;
    private readonly System.Windows.Forms.Timer _watchdog;
    private Rectangle _target;
    private IReadOnlyList<Rectangle> _holes = [];
    private bool _topMost;
    private int _dpi;
    private readonly Dictionary<string, BrowserOverlay> _browsers = new();

    public event Action<JsonObject>? MessageReceived;

    public EdgeWindow()
    {
        Text = "Xeneon Deck";
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Color.Black;

        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = Color.Black };
        Controls.Add(_web);

        // Sicherheitsnetz: "Desktop anzeigen" (Win+D) o. Ae. blendet das Fenster aus -> zurueckholen.
        _watchdog = new System.Windows.Forms.Timer { Interval = 1500 };
        _watchdog.Tick += (_, _) => EnsurePlacement();
    }

    public WebView2 View => _web;

    public bool HasTarget => !_target.IsEmpty;

    private bool _allowFocus;
    private IntPtr _previousForeground;

    /// <summary>
    /// Fokus erlauben (wenn die Maus auf dem Edge freigegeben ist): Antippen/Klicken aktiviert das
    /// Fenster, damit auch die Tastatur funktioniert. Beim Zuruecksetzen bekommt das vorherige Fenster
    /// (z. B. das Spiel) den Fokus zurueck.
    /// </summary>
    [System.ComponentModel.DesignerSerializationVisibility(System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public bool AllowFocus
    {
        get => _allowFocus;
        set
        {
            if (_allowFocus == value) return;
            _allowFocus = value;
            if (!IsHandleCreated) return;
            long ex = GetWindowLongPtr(Handle, GWL_EXSTYLE).ToInt64();
            ex = value ? ex & ~(long)WS_EX_NOACTIVATE : ex | WS_EX_NOACTIVATE;
            SetWindowLongPtr(Handle, GWL_EXSTYLE, new IntPtr(ex));
            if (!value && GetForegroundWindow() == Handle && _previousForeground != IntPtr.Zero && IsWindow(_previousForeground))
                SetForegroundWindow(_previousForeground);
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_TOOLWINDOW | (_allowFocus ? 0 : WS_EX_NOACTIVATE);
            return cp;
        }
    }

    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            await WebHost.InitAsync(_web, "shell/index.html", locked: true, msg => MessageReceived?.Invoke(msg));
            ApplyZoom();
        }
        catch (Exception ex)
        {
            Log.Write("WebView2 (Edge) konnte nicht starten: " + ex);
            MessageBox.Show("WebView2 konnte nicht gestartet werden.\n\n" + ex.Message, "Xeneon Deck",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        _watchdog.Start();
    }

    /// <summary>Setzt Zielbildschirm (physische Pixel), freie Bereiche und Vordergrund-Modus.</summary>
    public void Place(Rectangle bounds, IReadOnlyList<Rectangle> holes, bool topMost)
    {
        _target = bounds;
        _holes = holes;
        _topMost = topMost;
        if (!IsHandleCreated)
        {
            // Erster Start: direkt am Ziel anlegen, damit nichts auf dem Hauptmonitor aufblitzt.
            if (bounds.IsEmpty) return;
            Bounds = bounds;
            Show();
        }

        if (bounds.IsEmpty)
        {
            Hide();
            return;
        }
        if (!Visible) Show();
        ApplyBounds();
        ApplyRegion();
    }

    /// <summary>1 CSS-Pixel = 1 Bildschirmpixel, unabhaengig von der Windows-Skalierung des Edge.</summary>
    private void ApplyZoom()
    {
        var scale = 96.0 / Math.Max(96, _dpi > 0 ? _dpi : DeviceDpi);
        try { if (_web.CoreWebView2 != null) _web.ZoomFactor = scale; } catch { }
        foreach (var b in _browsers.Values) b.SetDpiScale(scale);
    }

    private void ApplyBounds()
    {
        SetWindowPos(Handle, _topMost ? HWND_TOPMOST : HWND_NOTOPMOST,
            _target.X, _target.Y, _target.Width, _target.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
    }

    /// <summary>
    /// Schneidet die freien Bereiche aus dem Fenster heraus. Dort liegt dann z. B. das
    /// Virtual Stream Deck sichtbar und bedienbar, egal in welcher Reihenfolge die Fenster liegen.
    /// </summary>
    private void ApplyRegion()
    {
        if (_holes.Count == 0)
        {
            SetWindowRgn(Handle, IntPtr.Zero, true);
            return;
        }
        var rgn = CreateRectRgn(0, 0, _target.Width, _target.Height);
        foreach (var h in _holes)
        {
            var hole = CreateRectRgn(h.Left, h.Top, h.Right, h.Bottom);
            CombineRgn(rgn, rgn, hole, RGN_DIFF);
            DeleteObject(hole);
        }
        // Windows uebernimmt die Region (nicht selbst loeschen).
        if (SetWindowRgn(Handle, rgn, true) == 0) DeleteObject(rgn);
    }

    private void EnsurePlacement()
    {
        if (_target.IsEmpty || !IsHandleCreated) return;
        if (!Visible || IsIconic(Handle))
        {
            ShowWindow(Handle, SW_SHOWNOACTIVATE);
        }
        GetWindowRect(Handle, out var r);
        if (r.Left != _target.Left || r.Top != _target.Top || r.Right != _target.Right || r.Bottom != _target.Bottom)
        {
            ApplyBounds();
        }
    }

    public void Post(JsonObject msg) => WebHost.Post(_web, msg);

    // ------------------------------------------------------------------ Browser-Widgets

    /// <summary>Browserfenster eines Widgets anlegen/verschieben (Rechteck in Fensterpixeln).</summary>
    public void SetBrowser(string id, Rectangle rect, Rectangle tile, bool visible, int radius, string url, bool mobile, double zoom)
    {
        if (!_browsers.TryGetValue(id, out var b))
        {
            b = new BrowserOverlay(this);
            _browsers[id] = b;
            b.SetDpiScale(96.0 / Math.Max(96, _dpi > 0 ? _dpi : DeviceDpi));
            b.Configure(url, mobile, zoom);
            _ = InitBrowser(id, b);
        }
        else b.Configure(url, mobile, zoom);
        b.Place(rect, tile, visible, radius);
    }

    private async Task InitBrowser(string id, BrowserOverlay b)
    {
        try { await b.InitAsync(); }
        catch (Exception ex) { Log.Write($"Browser-Widget {id} konnte nicht starten: {ex.Message}"); }
    }

    public void BrowserCommand(string id, string action)
    {
        if (_browsers.TryGetValue(id, out var b)) b.Command(action);
    }

    /// <summary>Browserfenster entfernen, deren Widget es nicht mehr gibt.</summary>
    public void PruneBrowsers(ICollection<string> keep)
    {
        foreach (var id in _browsers.Keys.Where(k => !keep.Contains(k)).ToList())
        {
            _browsers[id].Dispose();
            _browsers.Remove(id);
        }
    }

    public void HideBrowsers()
    {
        foreach (var b in _browsers.Values) b.Place(Rectangle.Empty, Rectangle.Empty, false, 0);
    }

    public void Reload()
    {
        // Ohne Cache neu laden: auch Skripte der Widgets (z. B. /shared/deck.js) frisch holen
        try { _ = _web.CoreWebView2?.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}"); } catch { }
    }

    public void OpenDevTools()
    {
        try { _web.CoreWebView2?.OpenDevToolsWindow(); } catch { }
    }

    protected override void WndProc(ref Message m)
    {
        switch (m.Msg)
        {
            case WM_MOUSEACTIVATE when !_allowFocus:
                // Antippen aktiviert das Fenster nicht.
                m.Result = MA_NOACTIVATE;
                return;

            case WM_ACTIVATE when _allowFocus:
                // Maus freigegeben: Aktivieren erlaubt, vorheriges Fenster merken
                if ((m.WParam.ToInt64() & 0xFFFF) != WA_INACTIVE && m.LParam != IntPtr.Zero) _previousForeground = m.LParam;
                break;

            case WM_ACTIVATE:
                // Falls doch aktiviert wurde (z. B. durch WebView2), den Fokus sofort zurueckgeben.
                if ((m.WParam.ToInt64() & 0xFFFF) != WA_INACTIVE && m.LParam != IntPtr.Zero)
                {
                    var previous = m.LParam;
                    BeginInvoke(() => { if (IsWindow(previous)) SetForegroundWindow(previous); });
                }
                break;

            case WM_DPICHANGED:
                // Keine WinForms-Skalierung: Groesse kommt immer vom Bildschirm.
                if (!_target.IsEmpty) BeginInvoke(ApplyBounds);
                _dpi = (int)(m.WParam.ToInt64() & 0xFFFF);
                BeginInvoke(ApplyZoom);
                m.Result = IntPtr.Zero;
                return;
        }
        base.WndProc(ref m);
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        // Nur ueber "Beenden" im Tray schliessen.
        if (e.CloseReason == CloseReason.UserClosing && !TrayApp.Exiting)
        {
            e.Cancel = true;
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _watchdog.Dispose();
            foreach (var b in _browsers.Values) b.Dispose();
            _web.Dispose();
        }
        base.Dispose(disposing);
    }
}
