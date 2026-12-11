using System.Runtime.InteropServices;

namespace XeneonDeck.Edge;

/// <summary>
/// Liest den Touchscreen systemweit ueber Raw Input mit (nur lesen, Eingaben gehen unveraendert weiter).
/// So lassen sich Gesten auch ueber fremden Fenstern erkennen, die die Beruehrung selbst verarbeiten
/// (Virtual Stream Deck, Twitch-Player) und von denen die Oberflaeche nichts mitbekommt. Liest jeden
/// Finger eines Berichts; welche Geste das ist, entscheidet <see cref="Gestures"/>.
/// </summary>
internal sealed class RawTouch : NativeWindow, IDisposable
{
    /// <summary>Erkannte Gesten (Wischen, Antippen, Zusammenziehen).</summary>
    public TouchGestures Gestures { get; } = new();

    /// <summary>Bildschirm, auf den der Touchscreen abbildet (das Edge).</summary>
    public Rectangle Screen { get; set; }

    private readonly Dictionary<IntPtr, Device?> _devices = new();

    /// <summary>Ein Finger-Eintrag im Bericht: eigene Link Collection mit X/Y, Spitzenschalter und evtl. Kontakt-Nummer.</summary>
    private sealed record Slot(ushort LinkCollection, int MinX, int MaxX, int MinY, int MaxY, bool HasId);

    private sealed class Device(IntPtr preparsed, Slot[] slots, bool hasCount)
    {
        public IntPtr Preparsed { get; } = preparsed;
        public Slot[] Slots { get; } = slots;
        public bool HasCount { get; } = hasCount;
        /// <summary>Hybrid-Modus: Finger, die noch in Folgeberichten (mit Anzahl 0) kommen.</summary>
        public int Pending { get; set; }
    }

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

    /// <summary>Gibt jeden gueltigen Finger eines HID-Berichts an <see cref="Gestures"/> weiter.</summary>
    private void OnReport(Device d, IntPtr report, uint len)
    {
        var s = Screen;
        if (s.IsEmpty) return;
        // Wie viele Eintraege gelten: Die Anzahl steht im ersten Bericht eines Durchgangs, im Hybrid-Modus kommen
        // die uebrigen Finger in Folgeberichten mit Anzahl 0. Unbenutzte Eintraege enthalten Reste und zaehlen nicht.
        // Ohne Anzahl gilt wie bisher nur der erste Eintrag.
        int valid = 1;
        if (d.HasCount && HidP_GetUsageValue(HidP_Input, 0x0D, 0, 0x54, out var cnt, d.Preparsed, report, len) == HIDP_STATUS_SUCCESS)
        {
            int total = cnt > 0 ? (int)Math.Min(cnt, 32) : Math.Max(d.Pending, 1);
            valid = Math.Min(total, d.Slots.Length);
            d.Pending = total - valid;
        }
        long now = Environment.TickCount64;
        var usages = new ushort[16];
        for (int i = 0; i < valid; i++)
        {
            var slot = d.Slots[i];
            uint n = (uint)usages.Length;
            bool tip = HidP_GetUsages(HidP_Input, 0x0D, slot.LinkCollection, usages, ref n, d.Preparsed, report, len) == HIDP_STATUS_SUCCESS
                       && usages.Take((int)n).Contains((ushort)0x42);
            if (HidP_GetUsageValue(HidP_Input, 0x01, slot.LinkCollection, 0x30, out var rx, d.Preparsed, report, len) != HIDP_STATUS_SUCCESS) continue;
            if (HidP_GetUsageValue(HidP_Input, 0x01, slot.LinkCollection, 0x31, out var ry, d.Preparsed, report, len) != HIDP_STATUS_SUCCESS) continue;
            // Kontakt-Nummer, damit ein Finger ueber mehrere Berichte derselbe bleibt (ohne: die Position im Bericht)
            int id = slot.HasId && HidP_GetUsageValue(HidP_Input, 0x0D, slot.LinkCollection, 0x51, out var cid, d.Preparsed, report, len) == HIDP_STATUS_SUCCESS
                ? (int)cid : i;
            var p = new Point(
                s.Left + (int)((long)((int)rx - slot.MinX) * s.Width / (slot.MaxX - slot.MinX)),
                s.Top + (int)((long)((int)ry - slot.MinY) * s.Height / (slot.MaxY - slot.MinY)));
            Gestures.Report(id, tip, p, now);
        }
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
                    var all = vc.Take(vn).ToList();
                    // Ein Eintrag je Link Collection mit X und Y (bei Mehrfinger-Geraeten einer je Finger)
                    var slots = all.Where(v => v.UsagePage == 0x01 && v.Usage == 0x30).OrderBy(v => v.LinkCollection)
                        .Select(x => (x, y: all.FirstOrDefault(v => v.UsagePage == 0x01 && v.Usage == 0x31 && v.LinkCollection == x.LinkCollection)))
                        .Where(p => p.x.LogicalMax > p.x.LogicalMin && p.y.LogicalMax > p.y.LogicalMin)
                        .Select(p => new Slot(p.x.LinkCollection, p.x.LogicalMin, p.x.LogicalMax, p.y.LogicalMin, p.y.LogicalMax,
                            all.Any(v => v.UsagePage == 0x0D && v.Usage == 0x51 && v.LinkCollection == p.x.LinkCollection)))
                        .ToArray();
                    if (slots.Length > 0)
                    {
                        bool hasCount = all.Any(v => v.UsagePage == 0x0D && v.Usage == 0x54);
                        // Ohne Fingeranzahl ist unklar, welche Eintraege gelten: dann nur der erste (ein Finger)
                        d = new Device(pre, hasCount ? slots : slots[..1], hasCount);
                        var f = slots[0];
                        Log.Write($"Touchscreen erkannt (X {f.MinX}..{f.MaxX}, Y {f.MinY}..{f.MaxY}, {d.Slots.Length} Finger je Bericht).");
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
