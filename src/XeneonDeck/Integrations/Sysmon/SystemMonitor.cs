using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Sysmon;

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
