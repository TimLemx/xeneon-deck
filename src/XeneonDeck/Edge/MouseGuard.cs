using System.Runtime.InteropServices;
using static XeneonDeck.Core.Native;

namespace XeneonDeck.Edge;

/// <summary>
/// Haelt die echte Maus vom Xeneon Edge fern. Touch- und Stifteingaben (von Windows markiert)
/// werden durchgelassen. Laeuft auf einem eigenen Thread, damit die Maus nie wegen der
/// Oberflaeche ruckelt.
/// </summary>
internal sealed class MouseGuard : IDisposable
{
    private readonly LowLevelMouseProc _proc;
    private Thread? _thread;
    private uint _threadId;
    private IntPtr _hook;

    // Gesperrter Bereich in physischen Bildschirmpixeln; null = Sperre aus.
    private volatile ZoneBox? _zone;

    // Letzte Mausposition ausserhalb der Sperrzone (nur vom Hook-Thread benutzt).
    private POINT _lastGood;
    private bool _haveLastGood;

    private sealed record ZoneBox(Rectangle Rect);

    public MouseGuard() => _proc = HookCallback;

    public void Start()
    {
        if (_thread != null) return;
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() => Run(ready)) { IsBackground = true, Name = "MouseGuard", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
        ready.Wait(2000);
    }

    /// <summary>Setzt den gesperrten Bereich (oder hebt die Sperre mit null auf).</summary>
    public void SetZone(Rectangle? rect) => _zone = rect is { Width: > 0, Height: > 0 } r ? new ZoneBox(r) : null;

    private void Run(ManualResetEventSlim ready)
    {
        _threadId = GetCurrentThreadId();
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
            Log.Write("MouseGuard: SetWindowsHookEx fehlgeschlagen, Fehler " + Marshal.GetLastWin32Error());
        ready.Set();

        while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { /* Hooks brauchen nur eine laufende Nachrichtenschleife */ }

        if (_hook != IntPtr.Zero) UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private IntPtr HookCallback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        var zone = _zone;
        if (nCode < 0 || zone == null) return CallNextHookEx(_hook, nCode, wParam, lParam);

        try
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            uint extra = (uint)(info.dwExtraInfo.ToUInt64() & 0xFFFFFFFF);
            bool fromTouchOrPen = (extra & SIGNATURE_MASK) == MI_WP_SIGNATURE;
            bool injected = (info.flags & LLMHF_INJECTED) != 0;

            // Touch, Stift und von Programmen erzeugte Eingaben nicht anfassen.
            if (fromTouchOrPen || injected) return CallNextHookEx(_hook, nCode, wParam, lParam);

            var rect = zone.Rect;
            GetCursorPos(out var cur);
            bool curInZone = Contains(rect, cur);

            if ((int)wParam == WM_MOUSEMOVE)
            {
                var target = info.pt;

                // Der Cursor steht noch auf dem Edge (z. B. nach einer Beruehrung):
                // die Bewegung relativ zur letzten guten Position ausfuehren.
                if (curInZone)
                {
                    var from = _haveLastGood ? _lastGood : FallbackOutside(rect);
                    var moved = new POINT(from.X + (target.X - cur.X), from.Y + (target.Y - cur.Y));
                    var dest = Contains(rect, moved) || !OnAnyMonitor(moved) ? Slide(from, moved, rect) : moved;
                    Remember(dest);
                    SetCursorPos(dest.X, dest.Y);
                    return 1;
                }

                if (!Contains(rect, target))
                {
                    Remember(target);
                    return CallNextHookEx(_hook, nCode, wParam, lParam);
                }

                // Die Maus will auf den Edge: an der Kante entlanggleiten statt hineinzulaufen.
                var slid = Slide(cur, target, rect);
                Remember(slid);
                SetCursorPos(slid.X, slid.Y);
                return 1;
            }

            // Klick oder Mausrad, waehrend der Cursor (nach Touch) noch auf dem Edge steht:
            // nicht auf dem Edge ausloesen, sondern den Cursor zurueckholen.
            if (curInZone)
            {
                var back = _haveLastGood ? _lastGood : FallbackOutside(rect);
                SetCursorPos(back.X, back.Y);
                return 1;
            }
        }
        catch (Exception ex)
        {
            Log.Write("MouseGuard: " + ex.Message);
        }

        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    private void Remember(POINT p)
    {
        _lastGood = p;
        _haveLastGood = true;
    }

    private static bool Contains(Rectangle r, POINT p) => p.X >= r.Left && p.X < r.Right && p.Y >= r.Top && p.Y < r.Bottom;

    private static bool OnAnyMonitor(POINT p) => MonitorFromPoint(p, MONITOR_DEFAULTTONULL) != IntPtr.Zero;

    /// <summary>Haelt das Ziel an der Kante an, von der die Maus kommt, und laesst die andere Achse frei.</summary>
    private static POINT Slide(POINT from, POINT to, Rectangle r)
    {
        var p = to;
        if (from.Y < r.Top) p.Y = r.Top - 1;
        else if (from.Y >= r.Bottom) p.Y = r.Bottom;
        else if (from.X < r.Left) p.X = r.Left - 1;
        else if (from.X >= r.Right) p.X = r.Right;
        else return FallbackOutside(r);

        if (Contains(r, p) || !OnAnyMonitor(p)) return Contains(r, from) ? FallbackOutside(r) : from;
        return p;
    }

    /// <summary>Notfall-Position: Mitte des Hauptbildschirms.</summary>
    private static POINT FallbackOutside(Rectangle zone)
    {
        var b = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 800, 600);
        var p = new POINT(b.Left + b.Width / 2, b.Top + b.Height / 2);
        return Contains(zone, p) ? new POINT(zone.Left - 1, zone.Top - 1) : p;
    }

    public void Dispose()
    {
        _zone = null;
        if (_thread != null && _threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread?.Join(1000);
        _thread = null;
    }
}
