using System.Diagnostics;

namespace XeneonDeck.Update;

/// <summary>
/// Tauscht das Programm aus. Die laufende EXE ist gesperrt, deshalb macht das die neue EXE selbst: Sie startet aus
/// dem Zwischenordner als Helfer (<see cref="Arg"/>), wartet, bis die alte beendet ist, legt die alten Dateien als
/// "*.old" beiseite, kopiert die neuen in den Programmordner und startet von dort neu. Geht etwas schief, kommt
/// der alte Stand zurueck. Ablauf: docs/ARCHITECTURE.md#updates.
/// </summary>
internal static class UpdateApplier
{
    /// <summary>Befehlszeile des Helfers: <c>--apply-update &lt;Programmordner&gt; &lt;PID der alten EXE&gt; &lt;Version&gt;</c>.</summary>
    public const string Arg = "--apply-update";

    /// <summary>Befehlszeile nach dem Neustart: <c>--updated &lt;Version&gt;</c> (fuer die Meldung im Tray).</summary>
    public const string UpdatedArg = "--updated";

    private const string OldSuffix = ".old";

    /// <summary>Helfer aus dem Zwischenordner starten. Danach muss sich das laufende Programm beenden.</summary>
    public static void Launch(string stagedDir, string installDir, string version)
    {
        var psi = new ProcessStartInfo(Path.Combine(stagedDir, UpdatePackage.ExeName))
        {
            UseShellExecute = false,
            WorkingDirectory = stagedDir,
        };
        psi.ArgumentList.Add(Arg);
        psi.ArgumentList.Add(installDir);
        psi.ArgumentList.Add(Environment.ProcessId.ToString());
        psi.ArgumentList.Add(version);
        using var _ = Process.Start(psi) ?? throw new UpdateException("Das Update ließ sich nicht starten.");
    }

    /// <summary>Hauptprogramm des Helfers (aus Program.Main, vor der Einzelinstanz-Sperre).</summary>
    public static void Run(string[] args)
    {
        try
        {
            if (args.Length < 4 || !int.TryParse(args[2], out var pid)) return;
            var installDir = Path.GetFullPath(args[1]);
            var version = args[3];
            Log.Write($"Update auf {version}: warte auf das Ende von Prozess {pid}");
            if (!WaitForExit(pid))
            {
                Log.Write("Update abgebrochen: das alte Programm laeuft noch");
                return;
            }
            var ok = Install(AppContext.BaseDirectory, installDir);
            Log.Write(ok ? $"Update auf {version} installiert" : "Update fehlgeschlagen, alter Stand bleibt");
            var psi = new ProcessStartInfo(Path.Combine(installDir, UpdatePackage.ExeName))
            {
                UseShellExecute = false,
                WorkingDirectory = installDir,
            };
            if (ok) { psi.ArgumentList.Add(UpdatedArg); psi.ArgumentList.Add(version); }
            Process.Start(psi)?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Write("Update-Helfer fehlgeschlagen: " + ex);
        }
    }

    /// <summary>
    /// Inhalt von <paramref name="stagedDir"/> in <paramref name="installDir"/> uebernehmen. Ersetzt wird nur, was
    /// die neue Version mitbringt (EXE, web, README); alles andere im Ordner bleibt. False = alter Stand wiederhergestellt.
    /// </summary>
    public static bool Install(string stagedDir, string installDir, int retries = 20)
    {
        // Nur einen echten Programmordner ersetzen, nie irgendeinen Ordner von der Befehlszeile
        if (!File.Exists(Path.Combine(installDir, UpdatePackage.ExeName)) || !UpdatePackage.IsComplete(stagedDir))
        {
            Log.Write($"Update: {installDir} oder {stagedDir} ist kein Programmordner");
            return false;
        }
        var names = Directory.EnumerateFileSystemEntries(stagedDir).Select(p => Path.GetFileName(p)).ToList();
        var moved = new List<string>();
        var copied = new List<string>();
        try
        {
            RemoveBackups(installDir);
            foreach (var name in names)
            {
                var target = Path.Combine(installDir, name);
                if (!Exists(target)) continue;
                // Kurz nach dem Beenden halten WebView2-Prozesse manchmal noch Dateien offen
                Retry(() => Move(target, target + OldSuffix), retries);
                moved.Add(name);
            }
            foreach (var name in names)
            {
                copied.Add(name);
                Copy(Path.Combine(stagedDir, name), Path.Combine(installDir, name));
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Update: Dateien nicht ersetzt, stelle den alten Stand wieder her: " + ex.Message);
            foreach (var name in copied) TryDelete(Path.Combine(installDir, name));
            foreach (var name in moved)
            {
                var target = Path.Combine(installDir, name);
                try { Move(target + OldSuffix, target); }
                catch (Exception rex) { Log.Write($"Update: {name} nicht wiederhergestellt: {rex.Message}"); }
            }
            return false;
        }
    }

    /// <summary>Reste eines frueheren Updates entfernen: "*.old" neben Dateien, die die neue Version mitbringt.</summary>
    public static void RemoveBackups(string installDir)
    {
        foreach (var old in Directory.EnumerateFileSystemEntries(installDir, "*" + OldSuffix))
        {
            if (Exists(old[..^OldSuffix.Length])) TryDelete(old);
        }
    }

    private static bool WaitForExit(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.WaitForExit(TimeSpan.FromSeconds(60));
        }
        catch (ArgumentException) { return true; }   // schon beendet
    }

    private static bool Exists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void Move(string from, string to)
    {
        if (Directory.Exists(from)) Directory.Move(from, to);
        else File.Move(from, to);
    }

    private static void Copy(string from, string to)
    {
        if (File.Exists(from)) { File.Copy(from, to, overwrite: true); return; }
        Directory.CreateDirectory(to);
        foreach (var entry in Directory.EnumerateFileSystemEntries(from))
            Copy(entry, Path.Combine(to, Path.GetFileName(entry)));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, true);
            else if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex) { Log.Write($"Update: {path} nicht geloescht: {ex.Message}"); }
    }

    private static void Retry(Action action, int retries)
    {
        for (int i = 0; ; i++)
        {
            try { action(); return; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && i < retries) { Thread.Sleep(500); }
        }
    }
}
