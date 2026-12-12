using System.Drawing;
using System.Drawing.Imaging;
using XeneonDeck.Edge;

namespace XeneonDeck.Tests;

public class WallpaperServiceTests
{
    [Fact]
    public void Luma_LinksSchwarz_RechtsWeiss()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "bild.png");
        using (var bmp = new Bitmap(640, 360))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Black);
                g.FillRectangle(Brushes.White, 320, 0, 320, 360);
            }
            bmp.Save(file, ImageFormat.Png);
        }

        var data = Convert.FromBase64String(WallpaperService.Luma(file)!);
        Assert.Equal(WallpaperService.LumaW * WallpaperService.LumaH, data.Length);
        for (var y = 0; y < WallpaperService.LumaH; y++)
        {
            Assert.True(data[y * WallpaperService.LumaW + 8] < 5);
            Assert.True(data[y * WallpaperService.LumaW + 24] > 250);
        }
    }

    [Fact]
    public void Luma_KeinBild_IstNull()
    {
        using var dir = new TempDir();
        Assert.Null(WallpaperService.Luma(dir.File("bild.jpg", "kein Bild")));
    }
}
