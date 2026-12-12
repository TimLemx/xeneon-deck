using Xunit.Abstractions;
using XeneonDeck.Integrations.Sysmon;

namespace XeneonDeck.Tests;

public class GpuAdaptersTests(ITestOutputHelper output)
{
    private const ulong Gb = 1UL << 30;
    private static readonly GpuAdapter Igpu = new("luid_0x00000000_0x0000AAAA", "AMD Radeon(TM) Graphics", Gb / 2);
    private static readonly GpuAdapter Card = new("luid_0x00000000_0x0000BBBB", "AMD Radeon RX 9070 XT", 16 * Gb);

    private static Dictionary<string, double> Used(params (string Luid, double Bytes)[] used) => used.ToDictionary(u => u.Luid, u => u.Bytes);

    [Fact]
    public void Pick_NimmtDieGrafikkarte_AuchWennDieCpuGrafikMehrSpeicherBelegt()
    {
        var pick = GpuAdapters.Pick([Igpu, Card], Used((Igpu.Luid, 400e6), (Card.Luid, 0)));
        Assert.Equal((Card.Luid, Card.Name), pick);
    }

    [Fact]
    public void Pick_NurCpuGrafik_NimmtSie() =>
        Assert.Equal((Igpu.Luid, Igpu.Name), GpuAdapters.Pick([Igpu], Used((Igpu.Luid, 400e6))));

    [Fact]
    public void Pick_DieselbeKarteDoppelt_NimmtDieBenutzte()
    {
        var twin = Card with { Luid = "luid_0x00000000_0x0000CCCC" };
        Assert.Equal((Card.Luid, Card.Name), GpuAdapters.Pick([twin, Card], Used((twin.Luid, 0), (Card.Luid, 2e9))));
    }

    [Fact]
    public void Pick_OhneDxgi_NachBelegtemSpeicherUndOhneName() =>
        Assert.Equal((Card.Luid, (string?)null), GpuAdapters.Pick([], Used((Igpu.Luid, 1e6), (Card.Luid, 2e9))));

    [Fact]
    public void Pick_NurVirtuelleAdapter_KeineGpu() =>
        Assert.Null(GpuAdapters.Pick([], Used((Igpu.Luid, 0))));

    /// <summary>Auf dem echten Rechner (nur lesend): Name und LUID passen zu den Leistungsindikatoren.</summary>
    [Fact]
    public async Task List_PasstZuDenLeistungsindikatoren()
    {
        var adapters = GpuAdapters.List();
        foreach (var a in adapters) output.WriteLine(a.ToString());
        Assert.All(adapters, a => Assert.False(string.IsNullOrWhiteSpace(a.Name)));
        using var sampler = new SystemSampler(nvidia: false);
        sampler.Sample();
        await Task.Delay(1100);
        var gpu = sampler.Sample()["gpu"];
        output.WriteLine(gpu?.ToJsonString() ?? "keine GPU");
        if (gpu == null || adapters.All(a => a.DedicatedMemory == 0)) return;   // CI ohne Grafikkarte
        Assert.Equal(adapters.MaxBy(a => a.DedicatedMemory)!.Name, gpu["name"]?.GetValue<string>());
    }
}
