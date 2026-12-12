using XeneonDeck.Edge;

namespace XeneonDeck.Tests;

/// <summary>Gestenerkennung aus einzelnen Beruehrungen (was RawTouch vom Touchscreen liest).</summary>
public class TouchGesturesTests
{
    private sealed class Log
    {
        public readonly List<string> Events = [];
        public Log(TouchGestures g)
        {
            g.Swipe += (_, d) => Events.Add("swipe " + d);
            g.VSwipe += (_, d) => Events.Add("vswipe " + d);
            g.Tap += _ => Events.Add("tap");
            g.Pinch += d => Events.Add("pinch " + d);
            g.TwoFingerVSwipe += (p, d) => Events.Add($"two {d} {p.X},{p.Y}");
        }
    }

    /// <summary>Einen Finger von a nach b ziehen (in Schritten), Zeit in ms.</summary>
    private static long Drag(TouchGestures g, int id, Point a, Point b, long t, int steps = 5, bool lift = true)
    {
        for (int i = 0; i <= steps; i++, t += 20)
            g.Report(id, true, new Point(a.X + (b.X - a.X) * i / steps, a.Y + (b.Y - a.Y) * i / steps), t);
        if (lift) g.Report(id, false, b, t);
        return t;
    }

    /// <summary>Zwei Finger gleichzeitig bewegen, wie ein Touchscreen sie Bericht fuer Bericht meldet.</summary>
    private static long Two(TouchGestures g, Point a0, Point a1, Point b0, Point b1, long t, int steps = 8)
    {
        for (int i = 0; i <= steps; i++, t += 15)
        {
            g.Report(1, true, new Point(a0.X + (a1.X - a0.X) * i / steps, a0.Y + (a1.Y - a0.Y) * i / steps), t);
            g.Report(2, true, new Point(b0.X + (b1.X - b0.X) * i / steps, b0.Y + (b1.Y - b0.Y) * i / steps), t);
        }
        return t;
    }

    [Fact]
    public void EinFinger_WischenUndAntippenWieBisher()
    {
        var g = new TouchGestures();
        var log = new Log(g);
        Drag(g, 0, new(1000, 300), new(700, 310), 0);          // nach links -> naechste Seite
        Drag(g, 0, new(700, 300), new(1000, 290), 1000);       // nach rechts -> vorige Seite
        Drag(g, 0, new(500, 500), new(505, 300), 2000);        // nach oben -> naechstes im Stapel
        Drag(g, 0, new(500, 300), new(503, 302), 3000);        // antippen
        Drag(g, 0, new(500, 300), new(900, 300), 4000, steps: 60); // zu langsam (> 900 ms)
        Assert.Equal(["swipe 1", "swipe -1", "vswipe 1", "tap"], log.Events);
    }

    [Fact]
    public void Zusammenziehen_MeldetPinchEinmalSchonVorDemAbheben()
    {
        var g = new TouchGestures();
        var log = new Log(g);
        var t = Two(g, new(800, 360), new(1150, 360), new(1800, 360), new(1400, 360), 0);
        Assert.Equal(["pinch -1"], log.Events);                 // Finger liegen noch
        t = Two(g, new(1150, 360), new(1250, 360), new(1400, 360), new(1300, 360), t);
        g.Report(1, false, new(1250, 360), t);
        g.Report(2, false, new(1300, 360), t);
        // Kein zweites Pinch, und die Bewegung jedes einzelnen Fingers ist kein Wischen
        Assert.Equal(["pinch -1"], log.Events);
    }

    [Fact]
    public void Auseinanderziehen_MeldetPinchNachAussen()
    {
        var g = new TouchGestures();
        var log = new Log(g);
        var t = Two(g, new(1200, 360), new(900, 360), new(1400, 360), new(1700, 360), 0);
        g.Report(1, false, new(900, 360), t);
        g.Report(2, false, new(1700, 360), t);
        Assert.Equal(["pinch 1"], log.Events);
    }

    [Fact]
    public void ZweiFingerWischen_IstWederPinchNochSeitenwechsel()
    {
        var g = new TouchGestures();
        var log = new Log(g);
        var t = Two(g, new(1200, 300), new(800, 300), new(1400, 300), new(1000, 300), 0);
        g.Report(1, false, new(800, 300), t);
        g.Report(2, false, new(1000, 300), t);
        Assert.Empty(log.Events);
    }

    [Theory]
    [InlineData(600, 300, "two 1 1300,600")]    // nach oben: naechstes Widget im Stapel
    [InlineData(300, 600, "two -1 1300,300")]
    public void ZweiFingerSenkrecht_MeldetEinmalSchonVorDemAbheben(int from, int to, string expected)
    {
        var g = new TouchGestures();
        var log = new Log(g);
        var t = Two(g, new(1200, from), new(1210, to), new(1400, from), new(1390, to), 0);
        Assert.Equal([expected], log.Events);                    // Finger liegen noch
        g.Report(1, false, new(1210, to), t);
        g.Report(2, false, new(1390, to), t);
        Assert.Equal([expected], log.Events);
    }

    [Fact]
    public void ZweiFingerSenkrecht_NurEinerBewegtSichOderZuLangsam_IstNichts()
    {
        var g = new TouchGestures();
        var log = new Log(g);
        var t = Two(g, new(1000, 500), new(1000, 350), new(1400, 500), new(1400, 500), 0);
        g.Report(1, false, new(1000, 350), t);
        g.Report(2, false, new(1400, 500), t);
        Two(g, new(1200, 600), new(1200, 300), new(1400, 600), new(1400, 300), 5000, steps: 300);
        Assert.Empty(log.Events);
    }

    [Fact]
    public void SenkrechtesZusammenziehen_BleibtPinch()
    {
        var g = new TouchGestures();
        var log = new Log(g);
        Two(g, new(1200, 100), new(1200, 330), new(1210, 650), new(1210, 400), 0);
        Assert.Equal(["pinch -1"], log.Events);
    }

    [Fact]
    public void KleineBewegung_DichtBeieinander_IstKeinPinch()
    {
        // Abstand halbiert sich, aber nur um 60 px: Zittern zweier eng liegender Finger
        var g = new TouchGestures();
        var log = new Log(g);
        var t = Two(g, new(1000, 300), new(1030, 300), new(1120, 300), new(1090, 300), 0);
        g.Report(1, false, new(1030, 300), t);
        g.Report(2, false, new(1090, 300), t);
        Assert.Empty(log.Events);
    }

    [Fact]
    public void VerlorenesAbheben_BlockiertDieNaechsteGesteNicht()
    {
        var g = new TouchGestures();
        var log = new Log(g);
        Drag(g, 5, new(500, 300), new(600, 300), 0, lift: false);    // Abheben nie gemeldet
        Drag(g, 0, new(1000, 300), new(700, 300), 5000);              // viel spaeter: normales Wischen
        Assert.Equal(["swipe 1"], log.Events);
    }
}
