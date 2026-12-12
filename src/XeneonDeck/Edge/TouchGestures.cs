namespace XeneonDeck.Edge;

/// <summary>
/// Erkennt Gesten aus den einzelnen Beruehrungen, die <see cref="RawTouch"/> vom Touchscreen liest:
/// Wischen und Antippen mit einem Finger, Zusammen-/Auseinanderziehen und senkrechtes Wischen mit zwei Fingern.
/// Ohne Win32, damit sich die Erkennung im Unit-Test pruefen laesst.
/// </summary>
internal sealed class TouchGestures
{
    /// <summary>Waagerechte Wischgeste: Startpunkt (Bildschirmpixel) und Richtung (+1 = naechste Seite).</summary>
    public event Action<Point, int>? Swipe;

    /// <summary>Senkrechte Wischgeste: Startpunkt (Bildschirmpixel) und Richtung (+1 = nach oben gewischt = naechstes Widget im Stapel).</summary>
    public event Action<Point, int>? VSwipe;

    /// <summary>Kurzes Antippen ohne Bewegung (Bildschirmpixel).</summary>
    public event Action<Point>? Tap;

    /// <summary>
    /// Zwei Finger zusammengezogen (-1) oder auseinandergezogen (+1). Kommt schon, waehrend die Finger noch liegen,
    /// und hoechstens einmal je Beruehrung.
    /// </summary>
    public event Action<int>? Pinch;

    /// <summary>
    /// Zwei Finger zusammen senkrecht gewischt: Mitte zwischen den Fingern am Anfang und Richtung wie bei
    /// <see cref="VSwipe"/>. Kommt wie <see cref="Pinch"/> schon vor dem Abheben; je Beruehrung nur eins von beiden.
    /// </summary>
    public event Action<Point, int>? TwoFingerVSwipe;

    /// <summary>Abstand der Finger muss auf diesen Anteil schrumpfen (bzw. um seinen Kehrwert wachsen) ...</summary>
    private const double PinchRatio = 0.6;
    /// <summary>... und sich dabei um mindestens so viele Pixel aendern (kleine Zitterbewegungen zaehlen nicht).</summary>
    private const int PinchMinPx = 100;
    /// <summary>So weit (Pixel) muessen beide Finger in dieselbe Richtung, damit es Wischen mit zwei Fingern ist ...</summary>
    private const int TwoSwipeMinPx = 80;
    /// <summary>... und zwar in dieser Zeit (ms), wie beim Wischen mit einem Finger.</summary>
    private const long SwipeMaxMs = 900;
    /// <summary>Finger ohne Meldung so lange (ms): gilt als abgehoben (verlorener Bericht).</summary>
    private const long StaleMs = 1000;

    private sealed class Finger { public Point Start, Last; public long T0, Seen; }

    private readonly Dictionary<int, Finger> _fingers = new();
    private Finger? _primary;
    private bool _multi, _twoDone;
    private (int A, int B) _pair;
    private double _pinchStart;
    private Point _pairStartA, _pairStartB;
    private long _pairT0;

    /// <summary>Ein Kontakt aus einem Bericht des Touchscreens: liegt (<paramref name="tip"/>) oder wurde gerade abgehoben.</summary>
    public void Report(int id, bool tip, Point p, long now)
    {
        DropStale(now);
        if (tip) Down(id, p, now);
        else Up(id, now);
    }

    private void Down(int id, Point p, long now)
    {
        if (_fingers.TryGetValue(id, out var f)) { f.Last = p; f.Seen = now; }
        else
        {
            f = new Finger { Start = p, Last = p, T0 = now, Seen = now };
            if (_fingers.Count == 0) { _primary = f; _multi = false; _twoDone = false; _pinchStart = 0; }
            else _multi = true;
            _fingers[id] = f;
        }
        CheckTwoFingers(now);
    }

    private void CheckTwoFingers(long now)
    {
        if (_fingers.Count != 2) { _pinchStart = 0; return; }
        var ids = _fingers.Keys.Order().ToArray();
        var (a, b) = (_fingers[ids[0]].Last, _fingers[ids[1]].Last);
        double d = Math.Sqrt((double)(a.X - b.X) * (a.X - b.X) + (double)(a.Y - b.Y) * (a.Y - b.Y));
        // Neues Fingerpaar (zweiter Finger kam dazu, oder einer von dreien ging): ab hier messen
        if (_pinchStart == 0 || _pair != (ids[0], ids[1]))
        {
            _pair = (ids[0], ids[1]);
            _pinchStart = Math.Max(d, 1);
            (_pairStartA, _pairStartB, _pairT0) = (a, b, now);
            return;
        }
        if (_twoDone) return;
        if (d <= _pinchStart * PinchRatio && _pinchStart - d >= PinchMinPx) { _twoDone = true; Pinch?.Invoke(-1); }
        else if (d >= _pinchStart / PinchRatio && d - _pinchStart >= PinchMinPx) { _twoDone = true; Pinch?.Invoke(1); }
        else if (now - _pairT0 <= SwipeMaxMs && VerticalDir(_pairStartA, a) is var dir && dir != 0 && dir == VerticalDir(_pairStartB, b))
        {
            _twoDone = true;
            TwoFingerVSwipe?.Invoke(new Point((_pairStartA.X + _pairStartB.X) / 2, (_pairStartA.Y + _pairStartB.Y) / 2), dir);
        }
    }

    /// <summary>+1 = deutlich nach oben, -1 = deutlich nach unten, 0 = weder noch.</summary>
    private static int VerticalDir(Point from, Point to)
    {
        int dx = to.X - from.X, dy = to.Y - from.Y;
        return Math.Abs(dy) < TwoSwipeMinPx || Math.Abs(dy) <= 2 * Math.Abs(dx) ? 0 : dy < 0 ? 1 : -1;
    }

    private void Up(int id, long now)
    {
        if (!_fingers.Remove(id, out var f)) return;
        _pinchStart = 0;
        if (f != _primary) return;
        _primary = null;
        // Mit mehreren Fingern ist es keine Wischgeste (und kein Antippen)
        if (_multi) return;
        int dx = f.Last.X - f.Start.X, dy = f.Last.Y - f.Start.Y;
        long dt = now - f.T0;
        if (dt < 700 && Math.Abs(dx) < 25 && Math.Abs(dy) < 25) { Tap?.Invoke(f.Start); return; }
        if (dt > SwipeMaxMs) return;
        if (Math.Abs(dx) > 150 && Math.Abs(dx) > 2 * Math.Abs(dy))
            Swipe?.Invoke(f.Start, dx < 0 ? 1 : -1);
        else if (Math.Abs(dy) > 120 && Math.Abs(dy) > 2 * Math.Abs(dx))
            VSwipe?.Invoke(f.Start, dy < 0 ? 1 : -1);
    }

    /// <summary>Finger, zu denen das Abheben nie gemeldet wurde, vergessen (ohne Geste).</summary>
    private void DropStale(long now)
    {
        foreach (var (id, f) in _fingers.Where(kv => now - kv.Value.Seen > StaleMs).ToList())
        {
            _fingers.Remove(id);
            if (f == _primary) _primary = null;
            _pinchStart = 0;
        }
    }
}
