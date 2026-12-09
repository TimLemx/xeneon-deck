using System.Net.Http.Headers;
using System.Text.Json.Nodes;
using XeneonDeck.Config;

namespace XeneonDeck.Update;

/// <summary>
/// Sucht auf GitHub nach einer neueren Version (2 Minuten nach dem Start, dann alle 6 Stunden) und installiert sie,
/// wenn "autoUpdate" an ist (Standard) oder der Nutzer es in den Einstellungen anstoesst. Nur in veroeffentlichten
/// Versionen: nicht beim Entwickeln und nicht in lokalen Builds (Version 0.0.0). Ablauf: docs/ARCHITECTURE.md#updates.
/// </summary>
internal sealed class UpdateService : IDisposable
{
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly ConfigStore _config;
    private readonly SynchronizationContext _ui;
    private readonly HttpClient _http;
    private readonly System.Threading.Timer? _timer;
    private bool _busy;
    private string _text;
    private GitHubRelease? _available;

    /// <summary>Zustand fuer die Einstellungen geaendert (UI-Thread).</summary>
    public event Action? Changed;

    /// <summary>Der Helfer laeuft und wartet: das Programm muss sich jetzt beenden (UI-Thread).</summary>
    public event Action? Restarting;

    /// <summary>Version dieses Programms (aus dem Release-Tag; lokale Builds 0.0.0).</summary>
    public static string CurrentText { get; } = Application.ProductVersion.Split('+')[0];

    private static Version? Current { get; } = GitHubRelease.ParseVersion(CurrentText);
    private static string InstallDir => AppContext.BaseDirectory.TrimEnd(Path.DirectorySeparatorChar);
    private static string StagingRoot => Path.Combine(AppPaths.DataDir, "update");

    /// <summary>Nur veroeffentlichte Versionen aktualisieren sich selbst.</summary>
    public bool Active => !AppStatus.DevMode && Current is { } v && v > new Version(0, 0, 0);

    public UpdateService(ConfigStore config, SynchronizationContext ui)
    {
        _config = config;
        _ui = ui;
        _http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        // GitHub verlangt einen User-Agent; nur Programmname und Version
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("XeneonDeck", CurrentText));
        _text = Active ? "Noch nicht gesucht." : "Nur in veröffentlichten Versionen (nicht beim Entwickeln oder in lokalen Builds).";
        if (Active) _timer = new System.Threading.Timer(_ => _ui.Post(_ => _ = CheckAsync(), null), null, FirstCheck, Interval);
    }

    /// <summary>Zustand fuer die Einstellungen (in "state" und als Nachricht "update").</summary>
    public JsonObject Status() => new()
    {
        ["active"] = Active,
        ["busy"] = _busy,
        ["text"] = _text,
        ["latest"] = _available?.Version.ToString(),
    };

    /// <summary>Neueste Version abfragen; ist sie neuer und "autoUpdate" an, gleich installieren.</summary>
    public async Task CheckAsync()
    {
        if (!Active || _busy) return;
        SetState(true, "Suche nach einer neuen Version…");
        try
        {
            CleanUp();
            _available = await FetchLatestAsync();
            if (_available == null)
            {
                SetState(false, $"Aktuell (zuletzt gesucht um {DateTime.Now:HH:mm} Uhr).");
                return;
            }
            Log.Write($"Update: Version {_available.Version} ist verfuegbar");
            if (!_config.AutoUpdate)
            {
                SetState(false, $"Version {_available.Version} ist verfügbar.");
                return;
            }
            _busy = false;
            await InstallAsync();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>Bekannte neuere Version laden, pruefen und das Programm damit neu starten.</summary>
    public async Task InstallAsync()
    {
        if (!Active || _busy || _available is not { } release) return;
        try
        {
            SetState(true, $"Lade Version {release.Version}…");
            CheckWritable();
            var staged = await UpdatePackage.DownloadAsync(_http, release, StagingRoot, CancellationToken.None);
            SetState(true, $"Starte neu mit Version {release.Version}…");
            Log.Write($"Update: starte den Austausch auf {release.Version}");
            UpdateApplier.Launch(staged, InstallDir, release.Version.ToString());
            Restarting?.Invoke();
        }
        catch (Exception ex)
        {
            Fail(ex);
        }
    }

    /// <summary>Neueste Version, wenn sie neuer ist als diese; sonst null.</summary>
    private async Task<GitHubRelease?> FetchLatestAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, GitHubRelease.LatestApi);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        using var response = await _http.SendAsync(request, cts.Token);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;   // noch kein Release
        response.EnsureSuccessStatusCode();
        var release = GitHubRelease.Parse(JsonNode.Parse(await response.Content.ReadAsStringAsync(cts.Token)));
        if (release == null) throw new UpdateException("Die neueste Version auf GitHub ist unvollständig.");
        return release.Version > Current ? release : null;
    }

    /// <summary>Der Programmordner muss beschreibbar sein (nicht unter "Programme" ohne Adminrechte).</summary>
    private static void CheckWritable()
    {
        var probe = Path.Combine(InstallDir, ".update-test");
        try
        {
            File.WriteAllText(probe, "");
            File.Delete(probe);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new UpdateException($"Keine Schreibrechte in {InstallDir}. Xeneon Deck z. B. nach %LOCALAPPDATA%\\Programs\\XeneonDeck verschieben.");
        }
    }

    /// <summary>Reste des letzten Updates: Zwischenordner und "*.old" im Programmordner.</summary>
    private static void CleanUp()
    {
        try
        {
            if (Directory.Exists(StagingRoot)) Directory.Delete(StagingRoot, true);
            UpdateApplier.RemoveBackups(InstallDir);
        }
        catch (Exception ex) { Log.Write("Update: Reste nicht entfernt: " + ex.Message); }
    }

    private void Fail(Exception ex)
    {
        Log.Write("Update fehlgeschlagen: " + ex);
        var reason = ex switch
        {
            UpdateException => ex.Message,
            HttpRequestException or TaskCanceledException => "GitHub ist nicht erreichbar.",
            _ => "Unerwarteter Fehler, Details im Log.",
        };
        SetState(false, "Update fehlgeschlagen: " + reason);
    }

    private void SetState(bool busy, string text)
    {
        _busy = busy;
        _text = text;
        Changed?.Invoke();
    }

    public void Dispose()
    {
        _timer?.Dispose();
        _http.Dispose();
    }
}
