using System.Runtime.InteropServices;

namespace XeneonDeck.Edge;

/// <summary>
/// Liest den Touchscreen systemweit ueber Raw Input mit (nur lesen, Eingaben gehen unveraendert weiter).
/// So lassen sich Wischgesten auch ueber fremden Fenstern erkennen, die die Beruehrung selbst
/// verarbeiten (Virtual Stream Deck, Twitch-Player) und von denen die Oberflaeche nichts mitbekommt.
/// </summary>
internal sealed class RawTouch : NativeWindow, IDisposable
{
    /// <summary>Waagerechte Wischgeste: Startpunkt (Bildschirmpixel) und Richtung (+1 = naechste Seite).</summary>
    public event Action<Point, int>? Swipe;

    /// <summary>Senkrechte Wischgeste: Startpunkt (Bildschirmpixel) und Richtung (+1 = nach oben gewischt = naechstes Widget im Stapel).</summary>
    public event Action<Point, int>? VSwipe;

    /// <summary>Kurzes Antippen ohne Bewegung (Bildschirmpixel).</summary>
    public event Action<Point>? Tap;

    /// <summary>Bildschirm, auf den der Touchscreen abbildet (das Edge).</summary>
    public Rectangle Screen { get; set; }

    private readonly Dictionary<IntPtr, Device?> _devices = new();
    private Contact? _contact;

    private sealed record Device(IntPtr Preparsed, ushort LinkCollection, int MinX, int MaxX, int MinY, int MaxY, bool HasCount);
    private sealed class Contact { public Point Start; public Point Last; public long T0; public bool Multi; }

    public RawTouch()
    {
        CreateHandle(new CreateParams { Parent = new IntPtr(-3) }); // HWND_MESSAGE
        var rid = new RAWINPUTDEVICE[]
        {
            // Digitizer / Touchscreen; INPUTSINK = auch ohne Fokus
            new() { usUsagePage = 0x0D, usUsage = 0x04, dwFlags = RIDEV_INPUTSINK, hwndTarget = Handle },
        };
        if (!RegisterRawInputDevices(rid, 1, (uint)Marshal.SizeOf<RAWINPUTDEVICE>()))
            Log.Write("RawTouch: Registrierung fehlgeschlagen, Fehler " + Marshal.GetLastWin32Error());
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_INPUT)
        {
            try { OnInput(m.LParam); }
            catch (Exception ex) { Log.Write("RawTouch: " + ex.Message); }
        }
        base.WndProc(ref m);
    }

    private void OnInput(IntPtr hRaw)
    {
        uint size = 0;
        int header = Marshal.SizeOf<RAWINPUTHEADER>();
        GetRawInputData(hRaw, RID_INPUT, IntPtr.Zero, ref size, (uint)header);
        if (size == 0) return;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (GetRawInputData(hRaw, RID_INPUT, buf, ref size, (uint)header) != size) return;
            var h = Marshal.PtrToStructure<RAWINPUTHEADER>(buf);
            if (h.dwType != RIM_TYPEHID) return;
            var dev = GetDevice(h.hDevice);
            if (dev == null) return;

            uint sizeHid = (uint)Marshal.ReadInt32(buf, header);
            uint count = (uint)Marshal.ReadInt32(buf, header + 4);
            for (uint i = 0; i < count; i++)
                OnReport(dev, buf + header + 8 + (int)(i * sizeHid), sizeHid);
        }
        finally
        {
            Marshal.FreeHGlobal(buf);
        }
    }

    /// <summary>Wertet den ersten Kontakt (erster Finger) eines HID-Berichts aus.</summary>
    private void OnReport(Device d, IntPtr report, uint len)
    {
        // Mehr als ein Finger -> keine Wischgeste
        if (d.HasCount && HidP_GetUsageValue(HidP_Input, 0x0D, 0, 0x54, out var cnt, d.Preparsed, report, len) == HIDP_STATUS_SUCCESS
            && cnt > 1 && _contact != null) _contact.Multi = true;

        var usages = new ushort[16];
        uint n = (uint)usages.Length;
        bool tip = HidP_GetUsages(HidP_Input, 0x0D, d.LinkCollection, usages, ref n, d.Preparsed, report, len) == HIDP_STATUS_SUCCESS
                   && usages.Take((int)n).Contains((ushort)0x42);
        if (HidP_GetUsageValue(HidP_Input, 0x01, d.LinkCollection, 0x30, out var rx, d.Preparsed, report, len) != HIDP_STATUS_SUCCESS) return;
        if (HidP_GetUsageValue(HidP_Input, 0x01, d.LinkCollection, 0x31, out var ry, d.Preparsed, report, len) != HIDP_STATUS_SUCCESS) return;

        var s = Screen;
        if (s.IsEmpty || d.MaxX <= d.MinX || d.MaxY <= d.MinY) return;
        var p = new Point(
            s.Left + (int)((long)((int)rx - d.MinX) * s.Width / (d.MaxX - d.MinX)),
            s.Top + (int)((long)((int)ry - d.MinY) * s.Height / (d.MaxY - d.MinY)));

        if (tip)
        {
            if (_contact == null) _contact = new Contact { Start = p, Last = p, T0 = Environment.TickCount64 };
            else _contact.Last = p;
            return;
        }

        // Finger hoch: Geste auswerten
        var c = _contact;
        _contact = null;
        if (c == null || c.Multi) return;
        int dx = c.Last.X - c.Start.X, dy = c.Last.Y - c.Start.Y;
        long dt = Environment.TickCount64 - c.T0;
        if (dt < 700 && Math.Abs(dx) < 25 && Math.Abs(dy) < 25) { Tap?.Invoke(c.Start); return; }
        if (dt > 900) return;
        if (Math.Abs(dx) > 150 && Math.Abs(dx) > 2 * Math.Abs(dy))
            Swipe?.Invoke(c.Start, dx < 0 ? 1 : -1);
        else if (Math.Abs(dy) > 120 && Math.Abs(dy) > 2 * Math.Abs(dx))
            VSwipe?.Invoke(c.Start, dy < 0 ? 1 : -1);
    }

    private Device? GetDevice(IntPtr hDevice)
    {
        if (_devices.TryGetValue(hDevice, out var d)) return d;
        d = null;
        try
        {
            uint size = 0;
            GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, IntPtr.Zero, ref size);
            if (size > 0)
            {
                var pre = Marshal.AllocHGlobal((int)size); // bleibt fuer die Laufzeit erhalten
                GetRawInputDeviceInfo(hDevice, RIDI_PREPARSEDDATA, pre, ref size);
                if (HidP_GetCaps(pre, out var caps) == HIDP_STATUS_SUCCESS && caps.NumberInputValueCaps > 0)
                {
                    var vc = new HIDP_VALUE_CAPS[caps.NumberInputValueCaps];
                    ushort vn = caps.NumberInputValueCaps;
                    HidP_GetValueCaps(HidP_Input, vc, ref vn, pre);
                    var xs = vc.Take(vn).Where(v => v.UsagePage == 0x01 && v.Usage == 0x30).OrderBy(v => v.LinkCollection).ToList();
                    if (xs.Count > 0)
                    {
                        var x = xs[0];
                        var y = vc.Take(vn).FirstOrDefault(v => v.UsagePage == 0x01 && v.Usage == 0x31 && v.LinkCollection == x.LinkCollection);
                        bool hasCount = vc.Take(vn).Any(v => v.UsagePage == 0x0D && v.Usage == 0x54);
                        d = new Device(pre, x.LinkCollection, x.LogicalMin, x.LogicalMax, y.LogicalMin, y.LogicalMax, hasCount);
                        Log.Write($"Touchscreen erkannt (X {x.LogicalMin}..{x.LogicalMax}, Y {y.LogicalMin}..{y.LogicalMax}).");
                    }
                }
                if (d == null) Marshal.FreeHGlobal(pre);
            }
        }
        catch (Exception ex)
        {
            Log.Write("RawTouch: Geraet nicht lesbar – " + ex.Message);
        }
        _devices[hDevice] = d;
        return d;
    }

    public void Dispose()
    {
        foreach (var d in _devices.Values) if (d != null) Marshal.FreeHGlobal(d.Preparsed);
        _devices.Clear();
        DestroyHandle();
    }

    // ------------------------------------------------------------------ Win32 / HID

    private const int WM_INPUT = 0x00FF;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIDI_PREPARSEDDATA = 0x20000005;
    private const uint RIM_TYPEHID = 2;
    private const int HidP_Input = 0;
    private const int HIDP_STATUS_SUCCESS = 0x00110000;

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE { public ushort usUsagePage; public ushort usUsage; public uint dwFlags; public IntPtr hwndTarget; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTHEADER { public uint dwType; public uint dwSize; public IntPtr hDevice; public IntPtr wParam; }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage, UsagePage, InputReportByteLength, OutputReportByteLength, FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)] public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes, NumberInputButtonCaps, NumberInputValueCaps, NumberInputDataIndices,
            NumberOutputButtonCaps, NumberOutputValueCaps, NumberOutputDataIndices,
            NumberFeatureButtonCaps, NumberFeatureValueCaps, NumberFeatureDataIndices;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    private struct HIDP_VALUE_CAPS
    {
        [FieldOffset(0)] public ushort UsagePage;
        [FieldOffset(6)] public ushort LinkCollection;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(40)] public int LogicalMin;
        [FieldOffset(44)] public int LogicalMax;
        [FieldOffset(56)] public ushort Usage; // NotRange.Usage bzw. Range.UsageMin
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr hRawInput, uint command, IntPtr data, ref uint size, uint headerSize);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint command, IntPtr data, ref uint size);

    [DllImport("hid.dll")]
    private static extern int HidP_GetCaps(IntPtr preparsed, out HIDP_CAPS caps);

    [DllImport("hid.dll")]
    private static extern int HidP_GetValueCaps(int reportType, [Out] HIDP_VALUE_CAPS[] caps, ref ushort length, IntPtr preparsed);

    [DllImport("hid.dll")]
    private static extern int HidP_GetUsageValue(int reportType, ushort usagePage, ushort linkCollection, ushort usage,
        out uint value, IntPtr preparsed, IntPtr report, uint reportLength);

    [DllImport("hid.dll")]
    private static extern int HidP_GetUsages(int reportType, ushort usagePage, ushort linkCollection, [Out] ushort[] usages,
        ref uint length, IntPtr preparsed, IntPtr report, uint reportLength);
}
