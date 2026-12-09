using Xunit.Abstractions;
using XeneonDeck.Integrations.Sysmon;

namespace XeneonDeck.Tests;

/// <summary>Misst auf dem echten Rechner (nur lesend). GPU-Werte gibt es nicht ueberall (CI ohne Grafikkarte).</summary>
public class SystemSamplerTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Sample_LiefertCpuRamNetzUndLaufwerke()
    {
        using var sampler = new SystemSampler();
        sampler.Sample();                       // erste Messung: Raten (CPU, Netz) noch leer
        await Task.Delay(1100);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var s = sampler.Sample();
        output.WriteLine($"Messung: {sw.Elapsed.TotalMilliseconds:F1} ms");
        output.WriteLine(s.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));

        var cpu = s["cpu"]!.AsObject();
        Assert.False(string.IsNullOrWhiteSpace(cpu["name"]!.GetValue<string>()));
        Assert.InRange(cpu["load"]!.GetValue<double>(), 0, 100);
        Assert.Equal(Environment.ProcessorCount, cpu["cores"]!.AsArray().Count);

        Assert.True(s["ram"]!["total"]!.GetValue<long>() > s["ram"]!["used"]!.GetValue<long>());
        Assert.NotNull(s["net"]!["down"]);
        Assert.Contains(s["disks"]!.AsArray(), d => d!["total"]!.GetValue<long>() > 0);

        if (s["gpu"] is { } gpu) Assert.InRange(gpu["load"]!.GetValue<double>(), 0, 100);
    }

    [Fact]
    public async Task Gpu_OhneNvidiaTreiber_UeberLeistungsindikatoren()
    {
        using var sampler = new SystemSampler(nvidia: false);
        sampler.Sample();
        await Task.Delay(1100);
        var gpu = sampler.Sample()["gpu"];
        output.WriteLine(gpu?.ToJsonString() ?? "keine GPU-Indikatoren (z. B. CI ohne Grafikkarte)");
        if (gpu == null) return;
        Assert.InRange(gpu["load"]!.GetValue<double>(), 0, 100);
        Assert.True(gpu["memUsed"]!.GetValue<long>() > 0);
        Assert.Null(gpu["temp"]);
    }
}

public class SystemMonitorTests
{
    /// <summary>Fuehrt Post sofort aus und merkt sich die Aufrufe (statt eines UI-Threads).</summary>
    private sealed class Inline : SynchronizationContext
    {
        private readonly object _gate = new();
        public override void Post(SendOrPostCallback d, object? state) { lock (_gate) d(state); }
        public T Run<T>(Func<T> f) { lock (_gate) return f(); }
    }

    [Fact]
    public async Task MisstNurSolangeJemandFragt()
    {
        var ui = new Inline();
        using var monitor = new SystemMonitor(ui, idleStopMs: 1500);
        var changed = 0;
        monitor.Changed += () => changed++;

        Assert.True(ui.Run(monitor.State)["starting"]?.GetValue<bool>());
        await Task.Delay(1300);
        var state = ui.Run(monitor.State);
        Assert.NotNull(state["cpu"]);
        Assert.True(changed > 0);

        // Niemand fragt mehr: nach der Wartezeit stoppt die Messung, und es kommen keine Werte mehr
        await Task.Delay(3500);
        Assert.False(ui.Run(() => monitor.Running));
        var after = changed;
        await Task.Delay(1500);
        Assert.Equal(after, changed);
    }
}
