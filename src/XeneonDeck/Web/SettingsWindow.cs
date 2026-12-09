using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.WinForms;

namespace XeneonDeck.Web;

/// <summary>Normales Fenster auf dem Hauptmonitor zum Einrichten von Layout und Widgets.</summary>
internal sealed class SettingsWindow : Form
{
    private readonly WebView2 _web;

    public event Action<JsonObject>? MessageReceived;

    public SettingsWindow(Icon icon)
    {
        Text = "Xeneon Deck – Einstellungen";
        Icon = icon;
        StartPosition = FormStartPosition.Manual;
        MinimumSize = new Size(980, 640);
        BackColor = Color.FromArgb(16, 17, 20);

        var wa = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1600, 900);
        var size = new Size(Math.Min(1500, wa.Width - 80), Math.Min(1020, wa.Height - 80));
        Bounds = new Rectangle(wa.Left + (wa.Width - size.Width) / 2, wa.Top + (wa.Height - size.Height) / 2, size.Width, size.Height);

        _web = new WebView2 { Dock = DockStyle.Fill, DefaultBackgroundColor = BackColor };
        Controls.Add(_web);
    }

    protected override async void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        try
        {
            await WebHost.InitAsync(_web, "settings/index.html", locked: false, msg => MessageReceived?.Invoke(msg));
        }
        catch (Exception ex)
        {
            Log.Write("WebView2 (Einstellungen) konnte nicht starten: " + ex);
        }
    }

    public void Post(JsonObject msg) => WebHost.Post(_web, msg);

    public void Reload()
    {
        // Ohne Cache neu laden: auch Skripte der Widgets (z. B. /shared/deck.js) frisch holen
        try { _ = _web.CoreWebView2?.CallDevToolsProtocolMethodAsync("Page.reload", "{\"ignoreCache\":true}"); } catch { }
    }

    public void OpenDevTools()
    {
        try { _web.CoreWebView2?.OpenDevToolsWindow(); } catch { }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _web.Dispose();
        base.Dispose(disposing);
    }
}
