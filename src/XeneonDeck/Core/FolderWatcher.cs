namespace XeneonDeck.Core;

/// <summary>
/// Beobachtet einen Ordner samt Unterordnern und meldet Aenderungen gebuendelt auf dem UI-Thread:
/// viele Ereignisse kurz hintereinander (Speichern im Editor, Kopieren eines Ordners) ergeben einen Aufruf.
/// </summary>
internal sealed class FolderWatcher : IDisposable
{
    private readonly FileSystemWatcher _watcher;
    private readonly System.Windows.Forms.Timer _timer;
    private readonly HashSet<string> _paths = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="onChanged">Bekommt die geaenderten Pfade seit dem letzten Aufruf.</param>
    private FolderWatcher(string root, int delayMs, SynchronizationContext ui, Action<IReadOnlyCollection<string>> onChanged)
    {
        _timer = new System.Windows.Forms.Timer { Interval = delayMs };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            var paths = _paths.ToList();
            _paths.Clear();
            try { onChanged(paths); }
            catch (Exception ex) { Log.Write($"Aenderung in {root} nicht verarbeitet: {ex.Message}"); }
        };
        _watcher = new FileSystemWatcher(root) { IncludeSubdirectories = true };
        void Changed(string path) => ui.Post(_ =>
        {
            _paths.Add(path);
            _timer.Stop();
            _timer.Start();
        }, null);
        _watcher.Changed += (_, e) => Changed(e.FullPath);
        _watcher.Created += (_, e) => Changed(e.FullPath);
        _watcher.Deleted += (_, e) => Changed(e.FullPath);
        _watcher.Renamed += (_, e) => Changed(e.FullPath);
        _watcher.EnableRaisingEvents = true;
    }

    /// <summary>Legt den Ordner bei Bedarf an und beobachtet ihn; null (mit Log-Eintrag), wenn das nicht geht.</summary>
    public static FolderWatcher? TryCreate(string root, int delayMs, SynchronizationContext ui, Action<IReadOnlyCollection<string>> onChanged)
    {
        try
        {
            Directory.CreateDirectory(root);
            return new FolderWatcher(root, delayMs, ui, onChanged);
        }
        catch (Exception ex)
        {
            Log.Write($"Ordner {root} nicht beobachtbar: {ex.Message}");
            return null;
        }
    }

    public void Dispose()
    {
        _watcher.Dispose();
        _timer.Dispose();
    }
}
