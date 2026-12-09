using System.Drawing.Drawing2D;

namespace XeneonDeck.App;

/// <summary>Symbol fuer Tray und Fenster, zur Laufzeit gezeichnet (keine Bilddatei noetig).</summary>
internal static class AppIcon
{
    /// <summary>Abgerundetes Rechteck im Edge-Format mit Akzentbalken.</summary>
    public static Icon Create()
    {
        using var bmp = new Bitmap(64, 64);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var body = RoundedRect(new RectangleF(2, 16, 60, 32), 9);
            using var bg = new SolidBrush(Color.FromArgb(24, 26, 32));
            g.FillPath(bg, body);
            using var pen = new Pen(Color.FromArgb(124, 156, 255), 3.5f);
            g.DrawPath(pen, body);
            using var accent = new SolidBrush(Color.FromArgb(30, 215, 96));
            g.FillRectangle(accent, 12, 27, 14, 10);
            using var light = new SolidBrush(Color.FromArgb(230, 232, 240));
            g.FillRectangle(light, 31, 27, 21, 4);
            g.FillRectangle(light, 31, 34, 13, 3);
        }
        var h = bmp.GetHicon();
        var icon = (Icon)Icon.FromHandle(h).Clone();
        Native.DestroyIcon(h);
        return icon;
    }

    private static GraphicsPath RoundedRect(RectangleF r, float radius)
    {
        var p = new GraphicsPath();
        var d = radius * 2;
        p.AddArc(r.Left, r.Top, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Top, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
