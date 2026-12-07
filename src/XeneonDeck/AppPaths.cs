namespace XeneonDeck;

internal static class AppPaths
{
    public static string ConfigDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "XeneonDeck");

    public static string ConfigFile => Path.Combine(ConfigDir, "config.json");

    public static string DataDir { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XeneonDeck");

    public static string WebViewData => Path.Combine(DataDir, "WebView2");

    public static string LogFile => Path.Combine(DataDir, "log.txt");

    /// <summary>
    /// Ordner mit Shell, Einstellungen und Widgets. Beim Entwickeln (EXE liegt unter bin\)
    /// wird direkt der Quellordner "web" neben der .sln benutzt, damit Aenderungen sofort
    /// sichtbar sind. Sonst die Kopie neben der EXE.
    /// </summary>
    public static (string Path, bool IsSource) ResolveWebRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
        {
            if (dir.GetFiles("XeneonDeck.sln").Length > 0)
            {
                var src = Path.Combine(dir.FullName, "web");
                if (Directory.Exists(src)) return (src, true);
            }
        }
        return (Path.Combine(AppContext.BaseDirectory, "web"), false);
    }
}

internal static class Log
{
    private static readonly object Gate = new();

    public static void Write(string text)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.DataDir);
                var fi = new FileInfo(AppPaths.LogFile);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(AppPaths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {text}{Environment.NewLine}");
            }
        }
        catch { /* Logging darf nie stoeren */ }
    }
}
