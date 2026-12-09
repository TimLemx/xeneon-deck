using System.Runtime.InteropServices;
using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Sysmon;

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
