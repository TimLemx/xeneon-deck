using System.Text.Json.Nodes;
using XeneonDeck.Integrations;

namespace XeneonDeck.Integrations.Sysmon;

/// <summary>
/// System-Monitor (Widgets mit "host": "sysmon"): CPU, GPU, Arbeitsspeicher, Netzwerk, Laufwerke.
/// Misst nur, solange ein solches Widget im Layout ist (siehe <see cref="SystemMonitor"/>).
/// </summary>
internal sealed class SysmonIntegration : IHostIntegration
{
    private readonly SystemMonitor _monitor;

    public SysmonIntegration(IHostContext ctx)
    {
        _monitor = new SystemMonitor(ctx.Ui);
        _monitor.Changed += () => Changed?.Invoke();
    }

    public string Name => "sysmon";
    public event Action? Changed;

    /// <summary>Die Einstellungen brauchen die Messwerte nicht (sonst baut sich der Inspektor jede Sekunde neu auf).</summary>
    public JsonNode? StateFor(string widgetId, bool forSettings) => forSettings ? null : _monitor.State();

    public void Dispose() => _monitor.Dispose();
}
