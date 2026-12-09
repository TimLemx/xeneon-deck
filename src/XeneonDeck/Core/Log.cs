namespace XeneonDeck.Core;

/// <summary>Protokoll in %LOCALAPPDATA%\XeneonDeck\log.txt (wird bei 512 KB neu begonnen).</summary>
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
