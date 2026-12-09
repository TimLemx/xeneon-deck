using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace XeneonDeck.Integrations.Sysmon;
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
}
