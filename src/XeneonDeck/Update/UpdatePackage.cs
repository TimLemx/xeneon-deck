using System.IO.Compression;
using System.Security.Cryptography;

namespace XeneonDeck.Update;

/// <summary>
/// Laedt die ZIP einer neuen Version, prueft Groesse und SHA-256 (Angabe von GitHub) und entpackt sie in einen
/// Zwischenordner. Erst eine vollstaendige, gepruefte Kopie darf das Programm ersetzen (<see cref="UpdateApplier"/>).
/// </summary>
internal static class UpdatePackage
{
    /// <summary>Ordner in der ZIP (release.yml packt out/XeneonDeck).</summary>
    public const string AppFolder = "XeneonDeck";
    public const string ExeName = "XeneonDeck.exe";

    /// <summary>Herunterladen und entpacken. Liefert den Ordner mit der neuen EXE.</summary>
    public static async Task<string> DownloadAsync(HttpClient http, GitHubRelease release, string stagingRoot, CancellationToken ct)
    {
        Directory.CreateDirectory(stagingRoot);
        var zip = Path.Combine(stagingRoot, "update.zip");
        using (var response = await http.GetAsync(release.Download, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            if (response.Content.Headers.ContentLength is { } length && length != release.Size)
                throw new UpdateException("Die Datei auf GitHub hat eine andere Größe als angegeben.");
            await using var file = File.Create(zip);
            await response.Content.CopyToAsync(file, ct);
        }
        // Pruefen und Entpacken dauern bei ~45 MB spuerbar: nicht im UI-Thread
        return await Task.Run(() => Extract(zip, release.Sha256, release.Size, Path.Combine(stagingRoot, release.Version.ToString())), ct);
    }

    /// <summary>Groesse und SHA-256 pruefen, nach <paramref name="dest"/> entpacken, Inhalt pruefen.</summary>
    public static string Extract(string zip, string sha256, long size, string dest)
    {
        if (new FileInfo(zip).Length != size)
            throw new UpdateException("Der Download ist unvollständig.");
        string actual;
        using (var stream = File.OpenRead(zip)) actual = Convert.ToHexStringLower(SHA256.HashData(stream));
        if (!string.Equals(actual, sha256, StringComparison.OrdinalIgnoreCase))
            throw new UpdateException("Die Prüfsumme des Downloads stimmt nicht.");

        if (Directory.Exists(dest)) Directory.Delete(dest, true);
        // ExtractToDirectory bricht bei Eintraegen ab, die ausserhalb von dest landen wuerden
        ZipFile.ExtractToDirectory(zip, dest);
        var app = Path.Combine(dest, AppFolder);
        if (!IsComplete(app)) throw new UpdateException("Im Download fehlen Programmdateien.");
        return app;
    }

    /// <summary>Ordner enthaelt EXE und Web-Oberflaeche.</summary>
    public static bool IsComplete(string dir) =>
        File.Exists(Path.Combine(dir, ExeName)) && File.Exists(Path.Combine(dir, "web", "shell", "index.html"));
}

/// <summary>Update nicht moeglich; die Meldung ist fuer den Nutzer (deutsch).</summary>
internal sealed class UpdateException(string message) : Exception(message);
