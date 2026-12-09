using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using XeneonDeck.Update;

namespace XeneonDeck.Tests;

public class UpdateTests
{
    private const string Hash = "681bb7a0263f82f059e2f6b494ac178154bfcbd7e0ca94f3b7ce9c41a7ccd8ab";

    /// <summary>Antwort von /releases/latest wie von GitHub, einzelne Felder ueberschreibbar.</summary>
    private static JsonObject Release(string tag = "v1.2.3", string? url = null, string? digest = "sha256:" + Hash,
        string? name = null, bool prerelease = false) => new()
    {
        ["tag_name"] = tag, ["draft"] = false, ["prerelease"] = prerelease,
        ["assets"] = new JsonArray(new JsonObject
        {
            ["name"] = name ?? $"XeneonDeck-{tag.TrimStart('v')}-win-x64.zip",
            ["browser_download_url"] = url ?? $"https://github.com/TimLemx/xeneon-deck/releases/download/{tag}/XeneonDeck-{tag.TrimStart('v')}-win-x64.zip",
            ["digest"] = digest, ["size"] = 1234,
        }),
    };

    [Fact]
    public void Release_VollstaendigeAngaben()
    {
        var r = GitHubRelease.Parse(Release());
        Assert.NotNull(r);
        Assert.Equal(new Version(1, 2, 3), r.Version);
        Assert.Equal(Hash, r.Sha256);
        Assert.Equal(1234, r.Size);
    }

    [Theory]
    [InlineData("https://evil.example/releases/download/v1.2.3/XeneonDeck-1.2.3-win-x64.zip")]
    [InlineData("https://github.com/someone/xeneon-deck/releases/download/v1.2.3/XeneonDeck-1.2.3-win-x64.zip")]
    [InlineData("https://github.com/TimLemx/xeneon-deck/releases/download/v9.9.9/XeneonDeck-1.2.3-win-x64.zip")]
    [InlineData("http://github.com/TimLemx/xeneon-deck/releases/download/v1.2.3/XeneonDeck-1.2.3-win-x64.zip")]
    public void Release_NurAusDiesemRepository(string url) => Assert.Null(GitHubRelease.Parse(Release(url: url)));

    [Fact]
    public void Release_OhnePruefsummeOderPassendesAssetOderAlsVorabversion_Nicht()
    {
        Assert.Null(GitHubRelease.Parse(Release(digest: null)));
        Assert.Null(GitHubRelease.Parse(Release(digest: "sha1:abc")));
        Assert.Null(GitHubRelease.Parse(Release(name: "Source.zip")));
        Assert.Null(GitHubRelease.Parse(Release(prerelease: true)));
        Assert.Null(GitHubRelease.Parse(Release(tag: "v1.2.3-beta")));
        Assert.Null(GitHubRelease.Parse(Release(tag: "1.2.3")));
    }

    [Theory]
    [InlineData("0.2.1", true)]
    [InlineData("0.0.0-probe", false)]
    [InlineData("1.2", false)]
    [InlineData("1.2.3.4", false)]
    public void Version_NurDreiZahlen(string text, bool ok) => Assert.Equal(ok, GitHubRelease.ParseVersion(text) != null);

    // ------------------------------------------------------------ Paket pruefen und entpacken

    private static (string Zip, string Sha, long Size) Zip(TempDir dir, params string[] entries)
    {
        var path = Path.Combine(dir.Path, "update.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            foreach (var name in entries)
            {
                using var w = new StreamWriter(zip.CreateEntry(name).Open(), Encoding.UTF8);
                w.Write("neu:" + name);
            }
        }
        using var s = File.OpenRead(path);
        return (path, Convert.ToHexStringLower(SHA256.HashData(s)), new FileInfo(path).Length);
    }

    private static readonly string[] Complete = ["XeneonDeck/XeneonDeck.exe", "XeneonDeck/web/shell/index.html", "XeneonDeck/README.md"];

    [Fact]
    public void Paket_Vollstaendig_WirdEntpackt()
    {
        using var dir = new TempDir();
        var (zip, sha, size) = Zip(dir, Complete);
        var app = UpdatePackage.Extract(zip, sha, size, Path.Combine(dir.Path, "staged"));
        Assert.True(UpdatePackage.IsComplete(app));
    }

    [Fact]
    public void Paket_FalschePruefsummeOderGroesse_Abbruch()
    {
        using var dir = new TempDir();
        var (zip, sha, size) = Zip(dir, Complete);
        var dest = Path.Combine(dir.Path, "staged");
        Assert.Throws<UpdateException>(() => UpdatePackage.Extract(zip, new string('0', 64), size, dest));
        Assert.Throws<UpdateException>(() => UpdatePackage.Extract(zip, sha, size + 1, dest));
        Assert.False(Directory.Exists(dest));
    }

    [Fact]
    public void Paket_Unvollstaendig_Abbruch()
    {
        using var dir = new TempDir();
        var (zip, sha, size) = Zip(dir, "XeneonDeck/XeneonDeck.exe");
        Assert.Throws<UpdateException>(() => UpdatePackage.Extract(zip, sha, size, Path.Combine(dir.Path, "staged")));
    }

    [Fact]
    public void Paket_PfadAusserhalb_Abbruch()
    {
        using var dir = new TempDir();
        var (zip, sha, size) = Zip(dir, [.. Complete, "../../ausserhalb.txt"]);
        Assert.ThrowsAny<IOException>(() => UpdatePackage.Extract(zip, sha, size, Path.Combine(dir.Path, "a", "staged")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "ausserhalb.txt")));
    }

    // ------------------------------------------------------------ Austauschen

    /// <summary>Programmordner (alt) und Zwischenordner (neu) anlegen.</summary>
    private static (string Staged, string Install) Folders(TempDir dir)
    {
        foreach (var f in new[] { "XeneonDeck.exe", "web/shell/index.html", "web/alt-entfernt.js", "README.md", "eigene-notiz.txt" })
            dir.File(Path.Combine("install", f), "alt");
        foreach (var f in new[] { "XeneonDeck.exe", "web/shell/index.html", "web/neu.js", "README.md" })
            dir.File(Path.Combine("staged", f), "neu");
        return (Path.Combine(dir.Path, "staged"), Path.Combine(dir.Path, "install"));
    }

    [Fact]
    public void Austausch_ErsetztProgrammUndWeb_LaesstAnderesStehen()
    {
        using var dir = new TempDir();
        var (staged, install) = Folders(dir);

        Assert.True(UpdateApplier.Install(staged, install, retries: 0));

        Assert.Equal("neu", File.ReadAllText(Path.Combine(install, "XeneonDeck.exe")));
        Assert.True(File.Exists(Path.Combine(install, "web", "neu.js")));
        Assert.False(File.Exists(Path.Combine(install, "web", "alt-entfernt.js")));
        Assert.Equal("alt", File.ReadAllText(Path.Combine(install, "eigene-notiz.txt")));

        // Die Sicherung raeumt das naechste Programm weg
        Assert.True(Directory.Exists(Path.Combine(install, "web.old")));
        UpdateApplier.RemoveBackups(install);
        Assert.Empty(Directory.EnumerateFileSystemEntries(install, "*.old"));
    }

    [Fact]
    public void Austausch_Fehler_StelltAltenStandWiederHer()
    {
        using var dir = new TempDir();
        var (staged, install) = Folders(dir);

        // Eine gesperrte Datei in web/ verhindert das Beiseitelegen des Ordners
        using (File.Open(Path.Combine(install, "web", "shell", "index.html"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(UpdateApplier.Install(staged, install, retries: 0));

        Assert.Equal("alt", File.ReadAllText(Path.Combine(install, "XeneonDeck.exe")));
        Assert.Equal("alt", File.ReadAllText(Path.Combine(install, "web", "shell", "index.html")));
        Assert.True(File.Exists(Path.Combine(install, "web", "alt-entfernt.js")));
        Assert.Empty(Directory.EnumerateFileSystemEntries(install, "*.old"));
    }

    [Fact]
    public void Austausch_NurInEinenProgrammordner()
    {
        using var dir = new TempDir();
        var (staged, _) = Folders(dir);
        var other = Path.Combine(dir.Path, "irgendwo");
        Directory.CreateDirectory(other);

        Assert.False(UpdateApplier.Install(staged, other, retries: 0));
        Assert.Empty(Directory.EnumerateFileSystemEntries(other));
    }
}
