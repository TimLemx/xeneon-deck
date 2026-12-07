using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace XeneonDeck;

/// <summary>
/// Systemwerte fuer Widgets mit "host": "sysmon". Misst im Hintergrund einmal pro Sekunde, aber nur solange
/// jemand den Zustand abfragt (<see cref="State"/>): Gibt es kein solches Widget mehr, stoppt die Messung nach
/// wenigen Sekunden von selbst. Alle Entscheidungen fallen auf dem UI-Thread, gemessen wird auf einem Hintergrund-Thread.
/// </summary>
/// <param name="idleStopMs">So lange ohne Abfrage, dann stoppt die Messung (kuerzer nur in Tests).</param>
internal sealed class SystemMonitor(SynchronizationContext ui, int idleStopMs = 5000) : IDisposable
{
    private const int IntervalMs = 1000;

    private CancellationTokenSource? _cts;
    private long _lastWanted;
    private JsonObject? _state;

    /// <summary>Neue Messwerte (auf dem UI-Thread).</summary>
    public event Action? Changed;

    /// <summary>Letzte Messwerte; startet die Messung bei Bedarf. Nur auf dem UI-Thread aufrufen.</summary>
    public JsonObject State()
    {
        _lastWanted = Environment.TickCount64;
        if (_cts == null)
        {
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            _ = Task.Run(() => Loop(token));
        }
        return (JsonObject?)_state?.DeepClone() ?? new JsonObject { ["starting"] = true };
    }

    private async Task Loop(CancellationToken token)
    {
        SystemSampler? sampler = null;
        try
        {
            sampler = new SystemSampler();
            using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(IntervalMs));
            do
            {
                var sample = sampler.Sample();
                ui.Post(_ => Publish(sample, token), null);
            }
            while (await timer.WaitForNextTickAsync(token));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { Log.Write("System-Monitor: " + ex); }
        finally { sampler?.Dispose(); }
    }

    private void Publish(JsonObject sample, CancellationToken token)
    {
        if (token.IsCancellationRequested) return;
        if (Environment.TickCount64 - _lastWanted > idleStopMs) { Stop(); return; }   // kein Widget fragt mehr
        _state = sample;
        Changed?.Invoke();
    }

    /// <summary>Laeuft gerade eine Messung? (fuer Tests)</summary>
    internal bool Running => _cts != null;

    private void Stop()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = null;
        _state = null;
    }

    public void Dispose() => Stop();
}

/// <summary>
/// Liest CPU, GPU, Arbeitsspeicher, Netzwerk und Laufwerke, ohne Adminrechte und ohne Treiber:
/// CPU und GPU-Last ueber Windows-Leistungsindikatoren (PDH, wie der Task-Manager), NVIDIA-Karten zusaetzlich
/// ueber NVML aus dem Grafiktreiber (Temperatur, Leistung, Takt, Luefter). CPU-Temperaturen gibt es ohne
/// Treiber mit Adminrechten nicht; deshalb fehlen sie bewusst.
/// </summary>
internal sealed partial class SystemSampler : IDisposable
{
    private readonly Pdh.Query? _pdh;
    private readonly Pdh.Query.Counter? _cpuUtil, _cpuPerf, _cpuFreq, _gpu3d, _gpuMem;
    private readonly Nvml? _nvml;
    private readonly string _cpuName = CpuName();
    private readonly string? _gpuName = GpuName();
    private long _netDown = -1, _netUp = -1, _netTicks;
    private JsonArray? _disks;
    private int _diskAge;

    /// <param name="nvidia">false = NVML nicht benutzen (Tests des Wegs fuer AMD/Intel)</param>
    public SystemSampler(bool nvidia = true)
    {
        try
        {
            _pdh = new Pdh.Query();
            _cpuUtil = _pdh.Add(@"\Processor Information(*)\% Processor Utility");
            _cpuPerf = _pdh.Add(@"\Processor Information(_Total)\% Processor Performance");
            _cpuFreq = _pdh.Add(@"\Processor Information(_Total)\Processor Frequency");
            _gpu3d = _pdh.Add(@"\GPU Engine(*engtype_3D)\Utilization Percentage");
            _gpuMem = _pdh.Add(@"\GPU Adapter Memory(*)\Dedicated Usage");
            _pdh.Collect();   // Raten brauchen zwei Messungen; die erste liefert noch nichts
        }
        catch (Exception ex) { Log.Write("System-Monitor: Leistungsindikatoren nicht verfuegbar: " + ex.Message); }
        _nvml = nvidia ? Nvml.TryOpen() : null;
    }

    public JsonObject Sample()
    {
        try { _pdh?.Collect(); } catch (Exception ex) { Log.Write("System-Monitor: " + ex.Message); }
        var o = new JsonObject
        {
            ["cpu"] = Cpu(),
            ["ram"] = Ram(),
            ["net"] = Net(),
            ["disks"] = Disks(),
            ["uptime"] = Environment.TickCount64 / 1000,
        };
        if (Gpu() is { } gpu) o["gpu"] = gpu;
        return o;
    }

    // ---------------------------------------------------------------- CPU

    [GeneratedRegex(@"^(\d+),(\d+)$")]
    private static partial Regex CoreName();

    private JsonObject Cpu()
    {
        var o = new JsonObject { ["name"] = _cpuName, ["threads"] = Environment.ProcessorCount };
        var values = _cpuUtil?.Values();
        if (values == null) return o;
        if (values.TryGetValue("_Total", out var total)) o["load"] = Pct(total);
        // Kerne nach Gruppe und Nummer sortiert ("0,0", "0,1", ...)
        var cores = values
            .Select(kv => (m: CoreName().Match(kv.Key), v: kv.Value))
            .Where(x => x.m.Success)
            .OrderBy(x => int.Parse(x.m.Groups[1].Value)).ThenBy(x => int.Parse(x.m.Groups[2].Value))
            .Select(x => (JsonNode)Pct(x.v))
            .ToArray();
        if (cores.Length > 0) o["cores"] = new JsonArray(cores);
        if (_cpuPerf?.Value() is { } perf && _cpuFreq?.Value() is { } freq && freq > 0)
            o["mhz"] = (int)Math.Round(freq * perf / 100);
        return o;
    }

    /// <summary>Prozent, wie der Task-Manager auf 0..100 begrenzt, eine Nachkommastelle.</summary>
    private static double Pct(double v) => Math.Round(Math.Clamp(v, 0, 100), 1);

    private static string CpuName()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
            return (key?.GetValue("ProcessorNameString") as string)?.Trim() ?? "CPU";
        }
        catch { return "CPU"; }
    }

    // ---------------------------------------------------------------- GPU

    [GeneratedRegex(@"luid_0x[0-9a-fA-F]+_0x[0-9a-fA-F]+")]
    private static partial Regex Luid();

    private JsonObject? Gpu()
    {
        // NVIDIA: alles aus dem Treiber
        if (_nvml?.Read() is { } nv) return nv;

        // Sonst: Last und belegter Speicher wie im Task-Manager, je Grafikkarte (LUID); die Karte mit dem meisten
        // belegten Speicher gilt als die eigentliche (integrierte Grafik belegt kaum dedizierten Speicher).
        var mem = _gpuMem?.Values();
        if (mem == null || mem.Count == 0) return null;
        var byLuid = mem.GroupBy(kv => Luid().Match(kv.Key).Value).Where(g => g.Key.Length > 0)
            .ToDictionary(g => g.Key, g => g.Sum(kv => kv.Value));
        // Nur virtuelle Adapter (VM, Remotedesktop, "Microsoft Basic Display") belegen keinen dedizierten Speicher:
        // dann keine GPU melden, statt einer leeren Anzeige
        if (byLuid.Count == 0 || byLuid.Values.Max() <= 0) return null;
        var main = byLuid.MaxBy(kv => kv.Value).Key;
        var load = (_gpu3d?.Values() ?? []).Where(kv => kv.Key.Contains(main, StringComparison.OrdinalIgnoreCase)).Sum(kv => kv.Value);
        var o = new JsonObject { ["load"] = Pct(load), ["memUsed"] = (long)byLuid[main] };
        if (_gpuName != null) o["name"] = _gpuName;
        return o;
    }

    private static string? GpuName()
    {
        // Grafikkarte des Hauptbildschirms
        var dd = new DISPLAY_DEVICE { cb = Marshal.SizeOf<DISPLAY_DEVICE>() };
        for (uint i = 0; EnumDisplayDevices(null, i, ref dd, 0); i++)
        {
            if ((dd.StateFlags & 0x4) != 0) return dd.DeviceString.Trim();   // DISPLAY_DEVICE_PRIMARY_DEVICE
            dd.cb = Marshal.SizeOf<DISPLAY_DEVICE>();
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DISPLAY_DEVICE
    {
        public int cb;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int StateFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceID;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DISPLAY_DEVICE dd, uint flags);

    // ---------------------------------------------------------------- Arbeitsspeicher

    private static JsonObject Ram()
    {
        var m = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
        if (!GlobalMemoryStatusEx(ref m)) return new JsonObject();
        return new JsonObject { ["used"] = (long)(m.ullTotalPhys - m.ullAvailPhys), ["total"] = (long)m.ullTotalPhys };
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength, dwMemoryLoad;
        public ulong ullTotalPhys, ullAvailPhys, ullTotalPageFile, ullAvailPageFile, ullTotalVirtual, ullAvailVirtual, ullAvailExtendedVirtual;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX m);

    // ---------------------------------------------------------------- Netzwerk

    private JsonObject Net()
    {
        long down = 0, up = 0;
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
                var s = ni.GetIPStatistics();
                down += s.BytesReceived;
                up += s.BytesSent;
            }
        }
        catch (NetworkInformationException) { return new JsonObject(); }

        var now = Environment.TickCount64;
        var o = new JsonObject();
        // Erste Messung oder Adapter weggefallen (Zaehler kleiner): erst beim naechsten Mal eine Rate
        if (_netDown >= 0 && down >= _netDown && up >= _netUp && now > _netTicks)
        {
            var sec = (now - _netTicks) / 1000.0;
            o["down"] = (long)((down - _netDown) / sec);
            o["up"] = (long)((up - _netUp) / sec);
        }
        _netDown = down; _netUp = up; _netTicks = now;
        return o;
    }

    // ---------------------------------------------------------------- Laufwerke (alle 10 Messungen)

    private JsonArray Disks()
    {
        if (_disks == null || ++_diskAge >= 10)
        {
            _diskAge = 0;
            _disks = [];
            foreach (var d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    _disks.Add(new JsonObject
                    {
                        ["name"] = d.Name.TrimEnd('\\'),
                        ["label"] = d.VolumeLabel,
                        ["used"] = d.TotalSize - d.TotalFreeSpace,
                        ["total"] = d.TotalSize,
                    });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        return (JsonArray)_disks.DeepClone();
    }

    public void Dispose()
    {
        _pdh?.Dispose();
        _nvml?.Dispose();
    }

    // ================================================================ PDH (Windows-Leistungsindikatoren)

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

    // ================================================================ NVML (NVIDIA-Treiber)

    /// <summary>nvml.dll liegt bei installiertem NVIDIA-Treiber in System32. Fehlt sie, gibt es nur die PDH-Werte.</summary>
    internal sealed class Nvml : IDisposable
    {
        private readonly IntPtr _device;
        private readonly string _name;

        private Nvml(IntPtr device, string name) { _device = device; _name = name; }

        public static Nvml? TryOpen()
        {
            try
            {
                if (nvmlInit_v2() != 0) return null;
                if (nvmlDeviceGetCount_v2(out var count) != 0 || count == 0) { nvmlShutdown(); return null; }
                // Bei mehreren Karten die mit dem meisten Speicher
                IntPtr best = IntPtr.Zero;
                ulong bestMem = 0;
                for (uint i = 0; i < count; i++)
                {
                    if (nvmlDeviceGetHandleByIndex_v2(i, out var d) != 0) continue;
                    if (nvmlDeviceGetMemoryInfo(d, out var mem) == 0 && mem.total >= bestMem) { best = d; bestMem = mem.total; }
                }
                if (best == IntPtr.Zero) { nvmlShutdown(); return null; }
                var buf = new byte[96];
                var name = nvmlDeviceGetName(best, buf, (uint)buf.Length) == 0
                    ? System.Text.Encoding.UTF8.GetString(buf, 0, Math.Max(0, Array.IndexOf(buf, (byte)0))) : "NVIDIA";
                return new Nvml(best, name);
            }
            catch (DllNotFoundException) { return null; }
            catch (EntryPointNotFoundException) { return null; }
        }

        public JsonObject? Read()
        {
            var o = new JsonObject { ["name"] = _name };
            if (nvmlDeviceGetUtilizationRates(_device, out var u) == 0) o["load"] = (double)u.gpu;
            else return null;   // Karte weg (Treiber-Neustart): auf PDH ausweichen
            if (nvmlDeviceGetMemoryInfo(_device, out var m) == 0) { o["memUsed"] = (long)m.used; o["memTotal"] = (long)m.total; }
            if (nvmlDeviceGetTemperature(_device, 0, out var t) == 0) o["temp"] = (int)t;
            if (nvmlDeviceGetPowerUsage(_device, out var mw) == 0) o["power"] = (int)Math.Round(mw / 1000.0);
            if (nvmlDeviceGetClockInfo(_device, 0, out var mhz) == 0) o["mhz"] = (int)mhz;
            if (nvmlDeviceGetFanSpeed(_device, out var fan) == 0) o["fan"] = (int)fan;
            return o;
        }

        public void Dispose()
        {
            try { nvmlShutdown(); } catch { }
        }

        [StructLayout(LayoutKind.Sequential)] private struct Utilization { public uint gpu, memory; }
        [StructLayout(LayoutKind.Sequential)] private struct Memory { public ulong total, free, used; }

        [DllImport("nvml.dll")] private static extern int nvmlInit_v2();
        [DllImport("nvml.dll")] private static extern int nvmlShutdown();
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetCount_v2(out uint count);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetHandleByIndex_v2(uint index, out IntPtr device);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetName(IntPtr device, byte[] name, uint length);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetUtilizationRates(IntPtr device, out Utilization u);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetMemoryInfo(IntPtr device, out Memory m);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetTemperature(IntPtr device, int sensor, out uint celsius);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetPowerUsage(IntPtr device, out uint milliwatts);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetClockInfo(IntPtr device, int type, out uint mhz);
        [DllImport("nvml.dll")] private static extern int nvmlDeviceGetFanSpeed(IntPtr device, out uint percent);
    }
}
