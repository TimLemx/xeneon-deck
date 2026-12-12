using System.Runtime.InteropServices;

namespace XeneonDeck.Integrations.Sysmon;

/// <summary>Eine Grafikeinheit. Luid wie in den Leistungsindikatoren ("luid_0x00000000_0x0000C2A1").</summary>
internal sealed record GpuAdapter(string Luid, string Name, ulong DedicatedMemory);

/// <summary>Grafikeinheiten des Rechners aus DXGI und die Wahl der eigentlichen Grafikkarte.</summary>
internal static class GpuAdapters
{
    /// <summary>Alle echten Grafikeinheiten (ohne Software-Renderer). Leer, wenn DXGI nicht verfuegbar ist.</summary>
    public static IReadOnlyList<GpuAdapter> List()
    {
        var list = new List<GpuAdapter>();
        IDXGIFactory1? factory = null;
        try
        {
            var iid = typeof(IDXGIFactory1).GUID;
            if (CreateDXGIFactory1(ref iid, out factory) != 0 || factory == null) return list;
            for (uint i = 0; factory.EnumAdapters1(i, out var adapter) == 0 && adapter != null; i++)
            {
                try
                {
                    if (adapter.GetDesc1(out var d) != 0 || (d.Flags & SoftwareAdapter) != 0) continue;
                    list.Add(new GpuAdapter($"luid_0x{d.LuidHigh:X8}_0x{d.LuidLow:X8}", d.Description.Trim(), d.DedicatedVideoMemory));
                }
                finally { Marshal.ReleaseComObject(adapter); }
            }
        }
        catch (Exception ex) { Log.Write("System-Monitor: Grafikkarten nicht abrufbar: " + ex.Message); }
        finally { if (factory != null) Marshal.ReleaseComObject(factory); }
        return list;
    }

    /// <summary>
    /// Die eigentliche Grafikkarte: die mit dem meisten eigenen Speicher, denn die Grafikeinheit der CPU hat kaum
    /// eigenen. Der gerade belegte Speicher (used, je LUID) taugt dafuer nicht: Im Leerlauf belegt die CPU-Grafik
    /// oft mehr. Er entscheidet nur bei Gleichstand (virtuelle Bildschirme fuehren dieselbe Karte doppelt) und
    /// wenn DXGI die Einheiten nicht kennt (Name dann null). Null: keine echte Grafikkarte.
    /// </summary>
    public static (string Luid, string? Name)? Pick(IReadOnlyList<GpuAdapter> adapters, IReadOnlyDictionary<string, double> used)
    {
        var best = adapters
            .Where(a => a.DedicatedMemory > 0 && used.ContainsKey(a.Luid))
            .OrderByDescending(a => a.DedicatedMemory).ThenByDescending(a => used[a.Luid])
            .FirstOrDefault();
        if (best != null) return (best.Luid, best.Name);
        // Nur virtuelle Adapter (VM, Remotedesktop, "Microsoft Basic Display") belegen keinen dedizierten Speicher
        if (used.Count == 0 || used.Values.Max() <= 0) return null;
        return (used.MaxBy(kv => kv.Value).Key, null);
    }

    private const uint SoftwareAdapter = 2;   // DXGI_ADAPTER_FLAG_SOFTWARE

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DXGI_ADAPTER_DESC1
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string Description;
        public uint VendorId, DeviceId, SubSysId, Revision;
        public nuint DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        public uint LuidLow;
        public int LuidHigh;
        public uint Flags;
    }

    // Nur die letzten Methoden werden benutzt; die Platzhalter halten die Reihenfolge der COM-Tabelle ein.
    [ComImport, Guid("770aae78-f26f-4dba-a829-253c83d1b387"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIFactory1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumAdapters(); void MakeWindowAssociation(); void GetWindowAssociation(); void CreateSwapChain(); void CreateSoftwareAdapter();
        [PreserveSig] int EnumAdapters1(uint index, out IDXGIAdapter1? adapter);
    }

    [ComImport, Guid("29038f61-3839-4626-91fd-086879011a05"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDXGIAdapter1
    {
        void SetPrivateData(); void SetPrivateDataInterface(); void GetPrivateData(); void GetParent();
        void EnumOutputs(); void GetDesc(); void CheckInterfaceSupport();
        [PreserveSig] int GetDesc1(out DXGI_ADAPTER_DESC1 desc);
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid iid, out IDXGIFactory1? factory);
}
