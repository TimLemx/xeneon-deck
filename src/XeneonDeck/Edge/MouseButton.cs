using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using static XeneonDeck.Core.Native;

namespace XeneonDeck.Edge;

/// <summary>
/// Kleiner runder Knopf in einer Ecke des Edge (einstellbar): Maus auf dem Edge erlauben/sperren.
/// Eigenes Fenster ganz oben (ueber Widgets, Virtual Stream Deck und Browser-Widgets),
/// nimmt nie den Fokus. Weiche Kanten per Layered Window mit Alpha-Kanal.
/// </summary>
internal sealed class MouseButton : Form
{
    private const int WS_EX_LAYERED = 0x00080000;
    private readonly System.Windows.Forms.Timer _raise;
    private bool _allowed, _pressed;
    private int _size = 56;

    public event Action? Toggled;

    public MouseButton()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        AutoScaleMode = AutoScaleMode.None;
        Size = new Size(_size, _size);

        // Andere "TopMost"-Fenster (z. B. das angedockte Stream Deck) koennen sich davorschieben -> regelmaessig nach oben
        _raise = new System.Windows.Forms.Timer { Interval = 500 };
        _raise.Tick += (_, _) => Raise();
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW;
            return cp;
        }
    }

    /// <summary>
    /// In einer Ecke des Edge anzeigen (oder ausblenden mit leerem Rechteck).
    /// corner: "top-left" (Standard), "top-right", "bottom-left", "bottom-right".
    /// </summary>
    public void Place(Rectangle edge, bool allowed, int dpi, string? corner = null)
    {
        _allowed = allowed;
        if (edge.IsEmpty) { Hide(); _raise.Stop(); return; }
        _size = (int)Math.Round(56 * Math.Max(1.0, dpi / 96.0));
        int margin = (int)Math.Round(14 * Math.Max(1.0, dpi / 96.0));
        corner = (corner ?? "").ToLowerInvariant();
        int x = corner.EndsWith("right") ? edge.Right - margin - _size : edge.X + margin;
        int y = corner.StartsWith("bottom") ? edge.Bottom - margin - _size : edge.Y + margin;
        var b = new Rectangle(x, y, _size, _size);
        if (!Visible) Show();
        SetWindowPos(Handle, HWND_TOPMOST, b.X, b.Y, b.Width, b.Height, SWP_NOACTIVATE | SWP_SHOWWINDOW);
        Render();
        _raise.Start();
    }

    private void Raise()
    {
        if (Visible) SetWindowPos(Handle, HWND_TOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_MOUSEACTIVATE) { m.Result = MA_NOACTIVATE; return; }
        base.WndProc(ref m);
    }

    protected override void OnMouseDown(MouseEventArgs e) { _pressed = true; Render(); }

    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool inside = ClientRectangle.Contains(e.Location);
        _pressed = false;
        Render();
        if (inside && e.Button == MouseButtons.Left) Toggled?.Invoke();
    }

    // ------------------------------------------------------------------ Zeichnen

    private void Render()
    {
        if (!IsHandleCreated) return;
        int s = _size;
        using var bmp = new Bitmap(s, s, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            float k = s / 56f;
            var circle = new RectangleF(1, 1, s - 2, s - 2);
            var fill = _allowed ? Color.FromArgb(_pressed ? 255 : 235, 79, 124, 255) : Color.FromArgb(_pressed ? 220 : 165, 12, 14, 20);
            using (var br = new SolidBrush(fill)) g.FillEllipse(br, circle);
            using (var pen = new Pen(Color.FromArgb(_allowed ? 140 : 70, 255, 255, 255), 1.2f * k)) g.DrawEllipse(pen, circle);

            // Maus-Symbol
            var body = new RectangleF(20 * k, 13 * k, 16 * k, 25 * k);
            using var path = Rounded(body, 8 * k);
            var ink = Color.FromArgb(_allowed ? 255 : 215, 255, 255, 255);
            using (var pen = new Pen(ink, 2.4f * k)) { g.DrawPath(pen, path); g.DrawLine(pen, 28 * k, 17.5f * k, 28 * k, 22.5f * k); }
            if (!_allowed)
            {
                // Durchgestrichen = gesperrt
                using var slash = new Pen(Color.FromArgb(255, 255, 92, 92), 3f * k) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(slash, 15 * k, 41 * k, 41 * k, 15 * k);
            }
        }
        ApplyBitmap(bmp);
    }

    private static GraphicsPath Rounded(RectangleF r, float rad)
    {
        var p = new GraphicsPath();
        float d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    private void ApplyBitmap(Bitmap bmp)
    {
        IntPtr screenDc = GetDC(IntPtr.Zero), memDc = CreateCompatibleDC(screenDc);
        IntPtr hBmp = bmp.GetHbitmap(Color.FromArgb(0)), old = SelectObject(memDc, hBmp);
        try
        {
            var size = new SIZE { cx = bmp.Width, cy = bmp.Height };
            var src = new POINT(0, 0);
            var blend = new BLENDFUNCTION { BlendOp = 0, BlendFlags = 0, SourceConstantAlpha = 255, AlphaFormat = 1 };
            UpdateLayeredWindow(Handle, screenDc, IntPtr.Zero, ref size, memDc, ref src, 0, ref blend, 2 /* ULW_ALPHA */);
        }
        finally
        {
            SelectObject(memDc, old);
            DeleteObject(hBmp);
            DeleteDC(memDc);
            ReleaseDC(IntPtr.Zero, screenDc);
        }
    }

    [StructLayout(LayoutKind.Sequential)] private struct SIZE { public int cx, cy; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    private struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

    [DllImport("user32.dll")] private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, IntPtr pptDst, ref SIZE psize,
        IntPtr hdcSrc, ref POINT pprSrc, int crKey, ref BLENDFUNCTION pblend, int dwFlags);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);

    protected override void Dispose(bool disposing)
    {
        if (disposing) _raise.Dispose();
        base.Dispose(disposing);
    }
}
