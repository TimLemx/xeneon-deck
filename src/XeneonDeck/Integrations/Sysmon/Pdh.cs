using System.Runtime.InteropServices;

namespace XeneonDeck.Integrations.Sysmon;

/// <summary>Windows-Leistungsindikatoren (PDH), wie sie der Task-Manager benutzt.</summary>
internal static class Pdh
{
    private const uint PDH_FMT_DOUBLE = 0x00000200, PDH_FMT_NOCAP100 = 0x00008000;
    private const uint PDH_MORE_DATA = 0x800007D2;

    internal sealed class Query : IDisposable
    {
        private IntPtr _h;

        public Query()
        {
            var r = PdhOpenQueryW(null, IntPtr.Zero, out _h);
            if (r != 0) throw new InvalidOperationException($"PdhOpenQuery: 0x{r:X8}");
        }

        /// <summary>Zaehler mit englischem Pfad (unabhaengig von der Windows-Sprache). null = gibt es hier nicht.</summary>
        public Counter? Add(string path) =>
            PdhAddEnglishCounterW(_h, path, IntPtr.Zero, out var c) == 0 ? new Counter(c) : null;

        public void Collect() => PdhCollectQueryData(_h);

        public void Dispose()
        {
            if (_h != IntPtr.Zero) PdhCloseQuery(_h);
            _h = IntPtr.Zero;
        }

        internal sealed class Counter(IntPtr h)
        {
            public double? Value() =>
                PdhGetFormattedCounterValue(h, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, out _, out var v) == 0 && v.CStatus <= 1 ? v.Value : null;

            /// <summary>Alle Instanzen eines Zaehlers mit * (Instanzen kommen und gehen, PDH zaehlt sie je Messung neu).</summary>
            public Dictionary<string, double> Values()
            {
                var result = new Dictionary<string, double>(StringComparer.Ordinal);
                uint size = 0;
                var r = PdhGetFormattedCounterArrayW(h, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out _, IntPtr.Zero);
                if (r != PDH_MORE_DATA || size == 0) return result;
                var buf = Marshal.AllocHGlobal((int)size);
                try
                {
                    if (PdhGetFormattedCounterArrayW(h, PDH_FMT_DOUBLE | PDH_FMT_NOCAP100, ref size, out var count, buf) != 0) return result;
                    var itemSize = Marshal.SizeOf<PDH_FMT_COUNTERVALUE_ITEM>();
                    for (var i = 0; i < count; i++)
                    {
                        var item = Marshal.PtrToStructure<PDH_FMT_COUNTERVALUE_ITEM>(buf + i * itemSize);
                        if (item.Value.CStatus > 1) continue;
                        var name = Marshal.PtrToStringUni(item.Name) ?? "";
                        // Gleichnamige Instanzen (z. B. mehrere Engines) zusammenzaehlen
                        result[name] = result.GetValueOrDefault(name) + item.Value.Value;
                    }
                }
                finally { Marshal.FreeHGlobal(buf); }
                return result;
            }
        }
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct PDH_FMT_COUNTERVALUE
    {
        [FieldOffset(0)] public uint CStatus;
        [FieldOffset(8)] public double Value;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PDH_FMT_COUNTERVALUE_ITEM
    {
        public IntPtr Name;
        public PDH_FMT_COUNTERVALUE Value;
    }

    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhOpenQueryW(string? source, IntPtr userData, out IntPtr query);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] private static extern uint PdhAddEnglishCounterW(IntPtr query, string path, IntPtr userData, out IntPtr counter);
    [DllImport("pdh.dll")] private static extern uint PdhCollectQueryData(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhCloseQuery(IntPtr query);
    [DllImport("pdh.dll")] private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, out uint type, out PDH_FMT_COUNTERVALUE value);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)]
    private static extern uint PdhGetFormattedCounterArrayW(IntPtr counter, uint format, ref uint bufferSize, out uint itemCount, IntPtr items);
}
