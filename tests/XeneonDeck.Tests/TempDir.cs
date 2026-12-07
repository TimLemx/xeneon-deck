namespace XeneonDeck.Tests;

/// <summary>Temporaerer Ordner, der nach dem Test geloescht wird.</summary>
internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "xeneon-deck-tests", Guid.NewGuid().ToString("N"));

    public TempDir() => Directory.CreateDirectory(Path);

    public string File(string relative, string content)
    {
        var full = System.IO.Path.Combine(Path, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, content);
        return full;
    }

    public void Dispose()
    {
        try { Directory.Delete(Path, true); } catch { }
    }
}

internal static class Repo
{
    /// <summary>Wurzel des Repositorys (Ordner mit XeneonDeck.sln).</summary>
    public static string Root { get; } = Find();

    private static string Find()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (dir.GetFiles("XeneonDeck.sln").Length > 0) return dir.FullName;
        throw new InvalidOperationException("XeneonDeck.sln nicht gefunden");
    }

    public static string PathOf(params string[] parts) => System.IO.Path.Combine([Root, .. parts]);
}
