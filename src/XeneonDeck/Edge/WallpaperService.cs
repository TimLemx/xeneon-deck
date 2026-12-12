using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using XeneonDeck.Web;

namespace XeneonDeck.Edge;

/// <summary>
/// Liest den Windows-Desktophintergrund des Edge-Monitors (Bild, Anordnung, Farbe),
/// damit die Shell ihn als Standard-Hintergrund zeigen kann.
/// </summary>
internal static class WallpaperService
{
    /// <summary>Wird von WebHost unter https://host.xeneon.example/wallpaper ausgeliefert.</summary>
    public static string? CurrentFile { get; private set; }

    public static JsonObject Describe(Rectangle edgeBounds)
    {
        string? file = null;
        var position = "fill";
        var color = "#000000";

        try
        {
            var dw = (IDesktopWallpaper)new DesktopWallpaperClass();
            try
            {
                var monitorId = FindMonitorId(dw, edgeBounds);
                if (monitorId != null) file = dw.GetWallpaper(monitorId);
                position = dw.GetPosition() switch
                {
                    WallpaperPosition.Center => "center",
                    WallpaperPosition.Tile => "tile",
                    WallpaperPosition.Stretch => "stretch",
                    WallpaperPosition.Fit => "fit",
                    WallpaperPosition.Span => "span",
                    _ => "fill",
                };
                var c = dw.GetBackgroundColor();
                color = $"#{c & 0xFF:x2}{(c >> 8) & 0xFF:x2}{(c >> 16) & 0xFF:x2}";
            }
            finally
            {
                Marshal.ReleaseComObject(dw);
            }
        }
        catch (Exception ex)
        {
            Log.Write("Hintergrund konnte nicht gelesen werden: " + ex.Message);
        }

        // Windows-Spotlight, Diashow u. Ae. liefern teils keinen Pfad: dann das zuletzt gerenderte Bild.
        if (string.IsNullOrEmpty(file) || !File.Exists(file))
        {
            var transcoded = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                @"Microsoft\Windows\Themes\TranscodedWallpaper");
            file = File.Exists(transcoded) ? transcoded : null;
        }

        CurrentFile = file;
        var result = new JsonObject { ["position"] = position, ["color"] = color };
        if (file == null) return result;

        var size = ImageSize(file);
        var stamp = File.GetLastWriteTimeUtc(file).Ticks.ToString("x");
        result["url"] = $"{WebHost.HostOrigin}/wallpaper?v={stamp}{file.GetHashCode():x}";
        result["imgW"] = size.Width;
        result["imgH"] = size.Height;
        if (LumaOf(file, stamp) is { } luma) result["luma"] = new JsonObject { ["w"] = LumaW, ["h"] = LumaH, ["data"] = luma };

        var v = SystemInformation.VirtualScreen;
        result["virtual"] = new JsonObject { ["x"] = v.X, ["y"] = v.Y, ["w"] = v.Width, ["h"] = v.Height };
        result["edge"] = new JsonObject { ["x"] = edgeBounds.X, ["y"] = edgeBounds.Y, ["w"] = edgeBounds.Width, ["h"] = edgeBounds.Height };
        return result;
    }

    private static string? FindMonitorId(IDesktopWallpaper dw, Rectangle bounds)
    {
        string? best = null;
        long bestArea = 0;
        var count = dw.GetMonitorDevicePathCount();
        for (uint i = 0; i < count; i++)
        {
            var id = dw.GetMonitorDevicePathAt(i);
            if (string.IsNullOrEmpty(id)) continue;
            Native.RECT r;
            try { r = dw.GetMonitorRECT(id); } catch { continue; } // nicht verbundene Monitore
            var rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            var inter = Rectangle.Intersect(rect, bounds);
            long area = (long)inter.Width * inter.Height;
            if (area > bestArea) { bestArea = area; best = id; }
        }
        return best;
    }

    // Helligkeit des Bildes als grobes Raster: Danach hebt die Shell die Deckkraft zu durchsichtiger Kacheln an
    internal const int LumaW = 32, LumaH = 18;
    private static (string Key, string? Data) _luma;

    /// <summary>Raster des Bildes, zwischengespeichert: Describe laeuft jede Minute, das Bild wechselt selten.</summary>
    private static string? LumaOf(string file, string stamp)
    {
        var key = stamp + "|" + file;
        if (_luma.Key != key) _luma = (key, Luma(file));
        return _luma.Data;
    }

    /// <summary>Helligkeit (0–255, ein Byte je Feld, zeilenweise) als Base64. null, wenn sich das Bild nicht lesen laesst.</summary>
    internal static string? Luma(string file)
    {
        try
        {
            using var fs = File.OpenRead(file);
            using var img = Image.FromStream(fs, false, false);
            using var small = new Bitmap(LumaW, LumaH);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                g.DrawImage(img, new Rectangle(0, 0, LumaW, LumaH));
            }
            var data = new byte[LumaW * LumaH];
            for (var y = 0; y < LumaH; y++)
                for (var x = 0; x < LumaW; x++)
                {
                    var c = small.GetPixel(x, y);
                    data[y * LumaW + x] = (byte)Math.Round(.2126 * c.R + .7152 * c.G + .0722 * c.B);
                }
            return Convert.ToBase64String(data);
        }
        catch (Exception ex)
        {
            Log.Write("Helligkeit des Hintergrundbilds nicht lesbar: " + ex.Message);
            return null;
        }
    }

    private static Size ImageSize(string file)
    {
        try
        {
            using var fs = File.OpenRead(file);
            using var img = Image.FromStream(fs, false, false);
            return img.Size;
        }
        catch
        {
            return new Size(0, 0);
        }
    }

    public static string ContentType(string file)
    {
        try
        {
            Span<byte> head = stackalloc byte[12];
            using var fs = File.OpenRead(file);
            int n = fs.Read(head);
            if (n >= 3 && head[0] == 0xFF && head[1] == 0xD8) return "image/jpeg";
            if (n >= 4 && head[0] == 0x89 && head[1] == 0x50) return "image/png";
            if (n >= 2 && head[0] == 0x42 && head[1] == 0x4D) return "image/bmp";
            if (n >= 12 && head[8] == 0x57 && head[9] == 0x45) return "image/webp";
            if (n >= 3 && head[0] == 0x47 && head[1] == 0x49) return "image/gif";
        }
        catch { }
        return "image/jpeg";
    }

    private enum WallpaperPosition { Center = 0, Tile = 1, Stretch = 2, Fit = 3, Fill = 4, Span = 5 }

    [ComImport, Guid("C2CF3110-460E-4fc1-B9D0-8A1C0C9CC4BD")]
    private class DesktopWallpaperClass { }

    [ComImport, Guid("B92B56A9-8B55-4E14-9A89-0199BBB6F93B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDesktopWallpaper
    {
        void SetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID, [MarshalAs(UnmanagedType.LPWStr)] string wallpaper);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetWallpaper([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        [return: MarshalAs(UnmanagedType.LPWStr)] string GetMonitorDevicePathAt(uint monitorIndex);
        uint GetMonitorDevicePathCount();
        Native.RECT GetMonitorRECT([MarshalAs(UnmanagedType.LPWStr)] string monitorID);
        void SetBackgroundColor(uint color);
        uint GetBackgroundColor();
        void SetPosition(WallpaperPosition position);
        WallpaperPosition GetPosition();
    }
}
