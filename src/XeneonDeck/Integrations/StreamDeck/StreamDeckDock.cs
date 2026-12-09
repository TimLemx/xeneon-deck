using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using static XeneonDeck.Core.Native;

namespace XeneonDeck.Integrations.StreamDeck;

/// <summary>
/// Holt das Fenster des Virtual Stream Deck (Elgato Stream Deck App) automatisch in seine Kachel:
/// Fenster finden, mittig in die Kachel setzen, ueber dem Edge-Fenster halten und verhindern,
/// dass es beim Antippen den Fokus stiehlt. Kein Loch im Edge-Fenster: ist das Stream Deck
/// transparent, scheint die Kachel (Glas, Abdunkeln) durch.
/// </summary>
internal sealed class StreamDeckDock : IDisposable
{
    /// <param name="Visible">false = das Widget liegt auf einer anderen Seite: Fenster wegparken.</param>
    public sealed record Target(string WidgetId, Rectangle Edge, Rectangle Tile, string Title, string Align, bool NoActivate, bool Visible = true);

    /// <summary>Parkposition ausserhalb aller Bildschirme (wie bei minimierten Fenstern).</summary>
    private const int ParkX = -32000, ParkY = -32000;

    /// <summary>Angedocktes, sichtbares Deck in Bildschirmpixeln (fuer Wischgesten), sonst null.</summary>
    public Rectangle? ScreenRect { get; private set; }

    /// <summary>Letzte sichtbare Position, damit ein geparktes Deck beim Beenden zurueckkommt.</summary>
    private Point? _lastShown;

    private readonly System.Windows.Forms.Timer _timer;
    private Target? _target;
    private IntPtr _hwnd;
    private IntPtr _originalExStyle;
    private bool _exStyleChanged;
    private DateTime _lastLog = DateTime.MinValue;

    // Ereignis-Hooks auf den Stream-Deck-Prozess: Verschieben/Groessenaenderung sofort korrigieren
    private readonly WinEventProc _eventProc;
    private IntPtr _hookMoveSize, _hookLocation;
    private uint _hookPid;
    private bool _inEvent;

    /// <summary>Zustand fuer Widget und Einstellungen.</summary>
    public JsonObject Status { get; private set; } = new() { ["found"] = false };

    /// <summary>Loch oder Zustand hat sich geaendert.</summary>
    public event Action? Changed;

    public StreamDeckDock()
    {
        _eventProc = OnWinEvent;
        _timer = new System.Windows.Forms.Timer { Interval = 700 };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    public void SetTarget(Target? target)
    {
        _target = target;
        Tick();
    }

    private void Tick()
    {
        var t = _target;
        Rectangle? rect = null;
        var status = new JsonObject { ["found"] = false };

        if (t != null)
        {
            var windows = StreamDeckWindows();
            var candidates = windows.Where(w => w.Visible && IsVirtualDeck(w)).ToList();
            var match = candidates.FirstOrDefault(w => Matches(w.Title, t.Title));
            status["windows"] = new JsonArray(candidates.Where(w => w.Title.Length > 0)
                .Select(w => (JsonNode)JsonValue.Create(w.Title)!).Distinct().ToArray());
            status["appRunning"] = windows.Count > 0 || Process.GetProcessesByName("StreamDeck").Length > 0;

            if (match.Hwnd != IntPtr.Zero && !IsIconic(match.Hwnd))
            {
                Adopt(match.Hwnd, t.NoActivate);
                EnsureHooks(match.Hwnd);
                rect = Dock(match.Hwnd, t, raise: true);
                status["found"] = true;
                status["title"] = match.Title;
                if (rect is { } r) { status["w"] = r.Width; status["h"] = r.Height; }
                ScreenRect = rect is { } sr && t.Visible ? new Rectangle(t.Edge.X + sr.X, t.Edge.Y + sr.Y, sr.Width, sr.Height) : null;
            }
            else
            {
                ScreenRect = null;
                Release();
                if (DateTime.Now - _lastLog > TimeSpan.FromMinutes(2))
                {
                    _lastLog = DateTime.Now;
                    Log.Write("Virtual Stream Deck nicht gefunden. Sichtbare Stream-Deck-Fenster: " +
                              string.Join(" | ", windows.Where(w => w.Visible).Select(w => $"'{w.Title}' ({w.Class})")));
                }
            }
        }
        else
        {
            Release();
        }

        var changed = status.ToJsonString() != Status.ToJsonString();
        Status = status;
        if (changed) Changed?.Invoke();
    }

    /// <summary>Leer = automatisch: jedes Fenster der Stream-Deck-App, das kein App-Fenster ist.</summary>
    private static bool Matches(string title, string wanted) =>
        string.IsNullOrWhiteSpace(wanted) || title.Contains(wanted.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Das Virtual Stream Deck ist ein Qt-Werkzeugfenster (Klasse "Qt…QWindowToolSaveBits") und heisst wie
    /// die App "Stream Deck". Hauptfenster und Dialoge sind "Qt…QWindowIcon", Menues/Tooltips "Popup"/"ToolTip".
    /// </summary>
    private static bool IsVirtualDeck(Win w) =>
        w.Class.Contains("QWindowTool", StringComparison.Ordinal) && !w.Class.Contains("ToolTip", StringComparison.Ordinal);

    /// <summary>Setzt das Fenster in die Kachel und liefert seine sichtbare Flaeche relativ zum Edge.</summary>
    private Rectangle? Dock(IntPtr hwnd, Target t, bool raise)
    {
        GetWindowRect(hwnd, out var wr);
        // Sichtbarer Rahmen ohne unsichtbaren Schatten
        if (DwmGetWindowAttribute(hwnd, DWMWA_EXTENDED_FRAME_BOUNDS, out var vr, System.Runtime.InteropServices.Marshal.SizeOf<RECT>()) != 0)
            vr = wr;

        int w = vr.Right - vr.Left, h = vr.Bottom - vr.Top;
        if (w <= 0 || h <= 0) return null;

        var tile = t.Tile;
        int x = t.Align switch
        {
            "left" => tile.Left,
            "right" => tile.Right - w,
            _ => tile.Left + (tile.Width - w) / 2,
        };
        int y = tile.Top + (tile.Height - h) / 2;
        // Groesser als die Kachel: oben links anlegen
        if (w > tile.Width) x = tile.Left;
        if (h > tile.Height) y = tile.Top;

        int absX = t.Edge.X + x, absY = t.Edge.Y + y;
        if (!t.Visible) { absX = ParkX; absY = ParkY; }
        // Position setzen; im Timer zusaetzlich ueber dem Edge-Fenster halten
        bool moved = vr.Left != absX || vr.Top != absY;
        if (moved || raise)
        {
            uint flags = SWP_NOSIZE | SWP_NOACTIVATE;
            if (!moved) flags |= SWP_NOMOVE;
            if (!raise) flags |= SWP_NOZORDER;
            SetWindowPos(hwnd, HWND_TOPMOST, absX - (vr.Left - wr.Left), absY - (vr.Top - wr.Top), 0, 0, flags);
        }

        if (t.Visible) _lastShown = new Point(absX - (vr.Left - wr.Left), absY - (vr.Top - wr.Top));
        return new Rectangle(x, y, w, h);
    }

    private void Adopt(IntPtr hwnd, bool noActivate)
    {
        if (hwnd != _hwnd)
        {
            Release();
            _hwnd = hwnd;
            Log.Write("Virtual Stream Deck angedockt.");
        }
        if (noActivate && !_exStyleChanged)
        {
            _originalExStyle = GetWindowLongPtr(hwnd, GWL_EXSTYLE);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, new IntPtr(_originalExStyle.ToInt64() | WS_EX_NOACTIVATE));
            _exStyleChanged = true;
        }
        else if (!noActivate && _exStyleChanged)
        {
            RestoreStyle();
        }
    }

    private void RestoreStyle()
    {
        if (_exStyleChanged && _hwnd != IntPtr.Zero && IsWindow(_hwnd))
            SetWindowLongPtr(_hwnd, GWL_EXSTYLE, _originalExStyle);
        _exStyleChanged = false;
    }

    private void Release()
    {
        Unpark();
        RestoreStyle();
        Unhook();
        _hwnd = IntPtr.Zero;
    }

    /// <summary>Geparktes Fenster nicht ausserhalb des Bildschirms zuruecklassen.</summary>
    private void Unpark()
    {
        if (_hwnd == IntPtr.Zero || !IsWindow(_hwnd)) return;
        GetWindowRect(_hwnd, out var r);
        if (r.Left > ParkX + 1000) return;
        var p = _lastShown ?? new Point(100, 100);
        SetWindowPos(_hwnd, IntPtr.Zero, p.X, p.Y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }

    private void EnsureHooks(IntPtr hwnd)
    {
        GetWindowThreadProcessId(hwnd, out var pid);
        if (pid == _hookPid && _hookLocation != IntPtr.Zero) return;
        Unhook();
        _hookPid = pid;
        _hookMoveSize = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZEEND, IntPtr.Zero, _eventProc, pid, 0, WINEVENT_OUTOFCONTEXT);
        _hookLocation = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _eventProc, pid, 0, WINEVENT_OUTOFCONTEXT);
    }

    private void Unhook()
    {
        if (_hookMoveSize != IntPtr.Zero) UnhookWinEvent(_hookMoveSize);
        if (_hookLocation != IntPtr.Zero) UnhookWinEvent(_hookLocation);
        _hookMoveSize = _hookLocation = IntPtr.Zero;
        _hookPid = 0;
    }

    /// <summary>Kommt auf dem UI-Thread an, sobald das Stream-Deck-Fenster sich bewegt oder die Groesse aendert.</summary>
    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (hwnd != _hwnd || idObject != OBJID_WINDOW || _target is not { } t || _inEvent) return;
        _inEvent = true;
        try
        {
            if (eventType == EVENT_SYSTEM_MOVESIZESTART)
            {
                // Verschieben per Gedrueckthalten: Vorgang sofort abbrechen, das Deck bleibt in der Kachel.
                PostMessage(hwnd, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
                return;
            }

            var rect = Dock(hwnd, t, raise: false);
            // Groesse geaendert (Tasten/Zeilen im Stream Deck bearbeitet) -> Status + Kachel sofort nachziehen
            if (rect is { } r && (Status["w"]?.GetValue<int>() != r.Width || Status["h"]?.GetValue<int>() != r.Height))
                Tick();
        }
        catch (Exception ex)
        {
            Log.Write("StreamDeckDock: " + ex.Message);
        }
        finally
        {
            _inEvent = false;
        }
    }

    private readonly record struct Win(IntPtr Hwnd, string Title, string Class, bool Visible);

    private static List<Win> StreamDeckWindows()
    {
        var pids = new HashSet<uint>();
        foreach (var p in Process.GetProcessesByName("StreamDeck"))
        {
            pids.Add((uint)p.Id);
            p.Dispose();
        }
        var list = new List<Win>();
        if (pids.Count == 0) return list;

        var sb = new StringBuilder(256);
        var cls = new StringBuilder(256);
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var pid);
            if (!pids.Contains(pid)) return true;
            sb.Clear(); GetWindowText(h, sb, sb.Capacity);
            cls.Clear(); GetClassName(h, cls, cls.Capacity);
            var c = cls.ToString();
            if (c.Contains("Observer") || c.Contains("TrayIcon") || c.Contains("IME") || c == "_q_titlebar"
                || c.Contains("Popup") || c.Contains("ToolTip") || c.StartsWith("Chrome_")) return true;
            GetWindowRect(h, out var r);
            if (r.Right - r.Left < 40 || r.Bottom - r.Top < 40) return true;
            list.Add(new Win(h, sb.ToString(), c, IsWindowVisible(h)));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    public void Dispose()
    {
        _timer.Dispose();
        Unhook();
        Release();
    }
}
