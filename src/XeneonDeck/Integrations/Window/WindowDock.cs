using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using static XeneonDeck.Core.Native;

namespace XeneonDeck.Integrations.Window;

/// <summary>
/// Holt beliebige offene Fenster (z. B. Firefox, Chrome) in eine Widget-Kachel: genau auf die
/// Kachelgroesse bringen, ueber dem Edge-Fenster halten, Verschieben verhindern und auf anderen
/// Seiten wegparken. Beim Loesen kommt das Fenster an seine alte Stelle zurueck.
/// Gemerkt wird Programm + Fensterklasse, damit das Fenster nach einem Neustart wieder andockt.
/// </summary>
internal sealed class WindowDock : IDisposable
{
    /// <param name="Tile">Flaeche fuer das Fenster relativ zum Edge (Kachel ohne Leiste).</param>
    /// <param name="NoActivate">true = Antippen nimmt dem Spiel nicht den Fokus (keine Tastatur).</param>
    public sealed record Target(string WidgetId, Rectangle Edge, Rectangle Tile, bool Visible, bool NoActivate);

    private sealed class Docked
    {
        public IntPtr Hwnd;
        public string Process = "", Class = "", Title = "", Path = "";
        public RECT Original;
        public bool WasMaximized, ExChanged;
        public IntPtr OriginalEx;
        public IntPtr HookMove, HookLoc;
        public Rectangle? Screen;
    }

    private const int ParkX = -32000, ParkY = -32000;
    private const int SW_RESTORE = 9, SW_MAXIMIZE = 3;
    private const int DWMWA_CLOAKED = 14;
    private const uint GW_OWNER = 4;

    private static readonly string[] Browsers =
        ["firefox", "chrome", "msedge", "opera", "brave", "vivaldi", "librewolf", "waterfox", "zen", "floorp", "thorium", "arc", "chromium", "iexplore"];

    private static string StoreFile => System.IO.Path.Combine(AppPaths.DataDir, "docks.json");

    private readonly Dictionary<string, Docked> _docks = new();
    private readonly Dictionary<string, Target> _targets = new();
    private Dictionary<string, (string Process, string Class)> _remember = new();
    private readonly Dictionary<string, string?> _iconCache = new();
    private readonly System.Windows.Forms.Timer _timer;
    private readonly WinEventProc _eventProc;
    private bool _inEvent;
    private Rectangle _lastEdge;

    public event Action? Changed;

    public WindowDock()
    {
        _eventProc = OnWinEvent;
        Load();
        _timer = new System.Windows.Forms.Timer { Interval = 800 };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// <summary>Angedockte, sichtbare Fenster in Bildschirmpixeln (fuer Wischgesten).</summary>
    public IEnumerable<Rectangle> ScreenRects => _docks.Values.Where(d => d.Screen != null).Select(d => d.Screen!.Value);

    /// <summary>Alle Kacheln vom Typ "Fenster" (Position, Seite sichtbar?).</summary>
    public void SetTargets(IEnumerable<Target> targets)
    {
        var list = targets.ToList();
        _targets.Clear();
        foreach (var t in list) _targets[t.WidgetId] = t;
        if (list.Count > 0) _lastEdge = list[0].Edge;
        // Widget geloescht -> Fenster freigeben
        foreach (var id in _docks.Keys.Where(k => !_targets.ContainsKey(k)).ToList()) Release(id);
        foreach (var id in _remember.Keys.Where(k => !_targets.ContainsKey(k)).ToList()) { _remember.Remove(id); Save(); }
        Tick();
    }

    // ------------------------------------------------------------------ Andocken / Loesen

    public bool Dock(string widgetId, IntPtr hwnd)
    {
        if (!_targets.ContainsKey(widgetId) || !IsWindow(hwnd)) return false;
        // Schon in einer anderen Kachel? Dort loesen.
        foreach (var other in _docks.Where(kv => kv.Value.Hwnd == hwnd && kv.Key != widgetId).Select(kv => kv.Key).ToList()) Release(other, forget: true);
        Release(widgetId);

        GetWindowThreadProcessId(hwnd, out var pid);
        var info = ProcessInfo(pid);
        GetWindowRect(hwnd, out var orig);
        var d = new Docked
        {
            Hwnd = hwnd,
            Process = info.Name,
            Path = info.Path,
            Class = ClassOf(hwnd),
            Title = TitleOf(hwnd),
            Original = orig,
            WasMaximized = IsZoomed(hwnd),
        };
        if (IsIconic(hwnd) || d.WasMaximized) ShowWindow(hwnd, SW_RESTORE);
        _docks[widgetId] = d;
        d.HookMove = SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART, EVENT_SYSTEM_MOVESIZESTART, IntPtr.Zero, _eventProc, pid, 0, WINEVENT_OUTOFCONTEXT);
        d.HookLoc = SetWinEventHook(EVENT_OBJECT_LOCATIONCHANGE, EVENT_OBJECT_LOCATIONCHANGE, IntPtr.Zero, _eventProc, pid, 0, WINEVENT_OUTOFCONTEXT);
        _remember[widgetId] = (d.Process, d.Class);
        Save();
        Log.Write($"Fenster angedockt: {d.Process} – {d.Title}");
        Apply(widgetId, d, raise: true);
        Changed?.Invoke();
        return true;
    }

    public void Undock(string widgetId)
    {
        Release(widgetId, forget: true);
        Changed?.Invoke();
    }

    private void Release(string widgetId, bool forget = false)
    {
        if (forget && _remember.Remove(widgetId)) Save();
        if (!_docks.Remove(widgetId, out var d)) return;
        if (d.HookMove != IntPtr.Zero) UnhookWinEvent(d.HookMove);
        if (d.HookLoc != IntPtr.Zero) UnhookWinEvent(d.HookLoc);
        if (!IsWindow(d.Hwnd)) return;
        if (d.ExChanged) SetWindowLongPtr(d.Hwnd, GWL_EXSTYLE, d.OriginalEx);
        var o = d.Original;
        // Lag das Fenster vorher ausserhalb (geparkt) oder schon auf dem Edge (z. B. nach einem Absturz
        // noch angedockt), auf den Hauptbildschirm legen – sonst bliebe es beim Loesen einfach in der Kachel.
        var orig = Rectangle.FromLTRB(o.Left, o.Top, o.Right, o.Bottom);
        var edge = _lastEdge;
        if (o.Left <= ParkX + 1000 || (!edge.IsEmpty && edge.IntersectsWith(orig)))
        {
            var wa = System.Windows.Forms.Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1040);
            int w = Math.Min(Math.Max(orig.Width, 1200), wa.Width * 3 / 4), h = Math.Min(Math.Max(orig.Height, 800), wa.Height * 3 / 4);
            o = new RECT { Left = wa.X + (wa.Width - w) / 2, Top = wa.Y + (wa.Height - h) / 2 };
            o.Right = o.Left + w; o.Bottom = o.Top + h;
        }
        SetWindowPos(d.Hwnd, HWND_NOTOPMOST, o.Left, o.Top, o.Right - o.Left, o.Bottom - o.Top, SWP_NOACTIVATE);
        if (d.WasMaximized) ShowWindow(d.Hwnd, SW_MAXIMIZE);
    }

    private void Tick()
    {
        bool changed = false;
        foreach (var (id, t) in _targets)
        {
            if (_docks.TryGetValue(id, out var d))
            {
                if (!IsWindow(d.Hwnd) || !IsWindowVisible(d.Hwnd))
                {
                    // Fenster geschlossen -> Kachel zeigt wieder die Auswahl (Programm bleibt gemerkt)
                    Release(id);
                    changed = true;
                    continue;
                }
                var title = TitleOf(d.Hwnd);
                if (title != d.Title) { d.Title = title; changed = true; }
                Apply(id, d, raise: true);
            }
            else if (_remember.TryGetValue(id, out var r))
            {
                // Nach Neustart/erneutem Oeffnen: gleiches Programm wieder andocken
                var w = ListRaw().FirstOrDefault(x => x.Process == r.Process && x.Class == r.Class && !_docks.Values.Any(o => o.Hwnd == x.Hwnd));
                if (w.Hwnd != IntPtr.Zero) { Dock(id, w.Hwnd); changed = false; }
            }
        }
        if (changed) Changed?.Invoke();
    }

    /// <summary>Fenster genau auf die Kachel setzen (oder wegparken, wenn die Seite nicht sichtbar ist).</summary>
    private void Apply(string id, Docked d, bool raise)
    {
        if (!_targets.TryGetValue(id, out var t)) return;
        var h = d.Hwnd;

        // Fokus-Verhalten wie das Edge: Maus gesperrt -> Antippen stiehlt dem Spiel nicht den Fokus
        if (t.NoActivate && !d.ExChanged)
        {
            d.OriginalEx = GetWindowLongPtr(h, GWL_EXSTYLE);
            SetWindowLongPtr(h, GWL_EXSTYLE, new IntPtr(d.OriginalEx.ToInt64() | WS_EX_NOACTIVATE));
            d.ExChanged = true;
        }
        else if (!t.NoActivate && d.ExChanged)
        {
            SetWindowLongPtr(h, GWL_EXSTYLE, d.OriginalEx);
            d.ExChanged = false;
        }

        GetWindowRect(h, out var wr);
        if (DwmGetWindowAttribute(h, DWMWA_EXTENDED_FRAME_BOUNDS, out var vr, Marshal.SizeOf<RECT>()) != 0) vr = wr;

        var edge = t.Edge;
        // Vollbild (Video im Browser ohne "nur im Fenster"-Einstellung): Fensterrechteck genau = Bildschirm -> in Ruhe lassen.
        // Maximierte Fenster ragen dagegen um den unsichtbaren Rahmen ueber den Bildschirm hinaus.
        if (t.Visible && wr.Left == edge.Left && wr.Top == edge.Top && wr.Right == edge.Right && wr.Bottom == edge.Bottom)
        {
            d.Screen = edge;
            return;
        }
        if (IsZoomed(h) || IsIconic(h)) ShowWindow(h, SW_RESTORE);

        // Sichtbarer Rahmen soll genau die Kachel fuellen; unsichtbare Schattenraender dazurechnen
        int l = vr.Left - wr.Left, tp = vr.Top - wr.Top, rr = wr.Right - vr.Right, b = wr.Bottom - vr.Bottom;
        var tile = t.Tile;
        int x = edge.X + tile.X - l, y = edge.Y + tile.Y - tp;
        int w = tile.Width + l + rr, hh = tile.Height + tp + b;
        if (!t.Visible) { x = ParkX; y = ParkY; }

        bool moved = wr.Left != x || wr.Top != y || wr.Right - wr.Left != w || wr.Bottom - wr.Top != hh;
        if (moved || raise)
        {
            uint flags = SWP_NOACTIVATE;
            if (!moved) flags |= SWP_NOMOVE | SWP_NOSIZE;
            if (!raise) flags |= SWP_NOZORDER;
            SetWindowPos(h, HWND_TOPMOST, x, y, w, hh, flags);
        }
        d.Screen = t.Visible ? new Rectangle(edge.X + tile.X, edge.Y + tile.Y, tile.Width, tile.Height) : null;
    }

    private void OnWinEvent(IntPtr hook, uint eventType, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (idObject != OBJID_WINDOW || _inEvent) return;
        var entry = _docks.FirstOrDefault(kv => kv.Value.Hwnd == hwnd);
        if (entry.Value == null) return;
        _inEvent = true;
        try
        {
            // Verschieben per Titelleiste abbrechen: Fenster bleibt in der Kachel
            if (eventType == EVENT_SYSTEM_MOVESIZESTART) PostMessage(hwnd, WM_CANCELMODE, IntPtr.Zero, IntPtr.Zero);
            else Apply(entry.Key, entry.Value, raise: false);
        }
        catch (Exception ex) { Log.Write("WindowDock: " + ex.Message); }
        finally { _inEvent = false; }
    }

    // ------------------------------------------------------------------ Zustand / Fensterliste

    public JsonObject State(string widgetId)
    {
        if (!_docks.TryGetValue(widgetId, out var d))
        {
            var o = new JsonObject { ["docked"] = null };
            if (_remember.TryGetValue(widgetId, out var r)) o["waitingFor"] = r.Process;
            return o;
        }
        return new JsonObject
        {
            ["docked"] = new JsonObject { ["title"] = d.Title, ["process"] = d.Process, ["icon"] = Icon(d.Path) },
        };
    }

    private readonly record struct Win(IntPtr Hwnd, string Title, string Class, string Process, string Path);

    /// <summary>Offene Fenster zum Andocken (Browser zuerst).</summary>
    public JsonArray ListWindows(bool browsersOnly)
    {
        var docked = _docks.Values.Select(d => d.Hwnd).ToHashSet();
        var arr = new JsonArray();
        foreach (var w in ListRaw()
                     .Where(w => !docked.Contains(w.Hwnd))
                     .Select(w => (w, browser: Browsers.Contains(w.Process.ToLowerInvariant())))
                     .Where(x => !browsersOnly || x.browser)
                     .OrderByDescending(x => x.browser).ThenBy(x => x.w.Process, StringComparer.OrdinalIgnoreCase))
        {
            arr.Add(new JsonObject
            {
                ["hwnd"] = w.w.Hwnd.ToInt64().ToString(),
                ["title"] = w.w.Title,
                ["process"] = w.w.Process,
                ["browser"] = w.browser,
                ["icon"] = Icon(w.w.Path),
            });
        }
        return arr;
    }

    private static List<Win> ListRaw()
    {
        var own = (uint)Environment.ProcessId;
        var list = new List<Win>();
        var names = new Dictionary<uint, (string Name, string Path)>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            if ((ex & WS_EX_TOOLWINDOW) != 0) return true;
            if (DwmGetInt(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
            var title = TitleOf(h);
            if (title.Length == 0) return true;
            var cls = ClassOf(h);
            if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") return true;
            GetWindowRect(h, out var r);
            if (r.Right - r.Left < 150 || r.Bottom - r.Top < 100) return true;
            GetWindowThreadProcessId(h, out var pid);
            if (pid == own) return true;
            if (!names.TryGetValue(pid, out var pi)) names[pid] = pi = ProcessInfo(pid);
            if (pi.Name.Length == 0 || pi.Name.Equals("StreamDeck", StringComparison.OrdinalIgnoreCase)
                || pi.Name.Equals("TextInputHost", StringComparison.OrdinalIgnoreCase)) return true;
            list.Add(new Win(h, title, cls, pi.Name, pi.Path));
            return true;
        }, IntPtr.Zero);
        return list;
    }

    private static (string Name, string Path) ProcessInfo(uint pid)
    {
        try
        {
            using var p = Process.GetProcessById((int)pid);
            string path = "";
            var hp = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
            if (hp != IntPtr.Zero)
            {
                var sb = new StringBuilder(1024);
                int len = sb.Capacity;
                if (QueryFullProcessImageName(hp, 0, sb, ref len)) path = sb.ToString();
                CloseHandle(hp);
            }
            return (p.ProcessName, path);
        }
        catch { return ("", ""); }
    }

    /// <summary>Programmsymbol als PNG-Daten-URL (zwischengespeichert).</summary>
    private string? Icon(string path)
    {
        if (string.IsNullOrEmpty(path)) return null;
        if (_iconCache.TryGetValue(path, out var c)) return c;
        string? url = null;
        try
        {
            using var ico = System.Drawing.Icon.ExtractAssociatedIcon(path);
            if (ico != null)
            {
                using var bmp = ico.ToBitmap();
                using var ms = new MemoryStream();
                bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                url = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
            }
        }
        catch { }
        _iconCache[path] = url;
        return url;
    }

    private static string TitleOf(IntPtr h) { var sb = new StringBuilder(512); GetWindowText(h, sb, sb.Capacity); return sb.ToString(); }
    private static string ClassOf(IntPtr h) { var sb = new StringBuilder(256); GetClassName(h, sb, sb.Capacity); return sb.ToString(); }

    // ------------------------------------------------------------------ Speicher

    private void Load()
    {
        try
        {
            if (!File.Exists(StoreFile) || JsonNode.Parse(File.ReadAllText(StoreFile)) is not JsonObject o) return;
            foreach (var (k, v) in o)
                if (v?["process"]?.GetValue<string>() is { } p && v["class"]?.GetValue<string>() is { } c) _remember[k] = (p, c);
        }
        catch { }
    }

    private void Save()
    {
        try
        {
            var o = new JsonObject();
            foreach (var (k, v) in _remember) o[k] = new JsonObject { ["process"] = v.Process, ["class"] = v.Class };
            File.WriteAllText(StoreFile, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }

    public void Dispose()
    {
        _timer.Dispose();
        // Beim Beenden alle Fenster zurueckgeben, aber gemerkt lassen (docken beim naechsten Start wieder an)
        foreach (var id in _docks.Keys.ToList()) Release(id);
    }

    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")] private static extern int DwmGetInt(IntPtr h, int attr, out int value, int size);
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
}
