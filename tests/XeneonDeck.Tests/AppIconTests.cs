using XeneonDeck.App;

namespace XeneonDeck.Tests;

public class AppIconTests
{
    [Fact]
    public void Symbol_ist_eingebettet_und_hat_klein_und_gross()
    {
        using var icon = AppIcon.Create();
        using var small = new Icon(icon, 16, 16);
        Assert.Equal(16, small.Width);

        // Verzeichnis der ICO-Datei: 256 px steht dort als 0
        using var s = typeof(AppIcon).Assembly.GetManifestResourceStream("XeneonDeck.ico")!;
        using var r = new BinaryReader(s);
        r.ReadUInt16(); r.ReadUInt16();
        var sizes = Enumerable.Range(0, r.ReadUInt16()).Select(_ => { var w = r.ReadByte(); r.ReadBytes(15); return w == 0 ? 256 : w; }).ToList();
        Assert.Contains(16, sizes);
        Assert.Contains(32, sizes);
        Assert.Contains(256, sizes);
    }
}
