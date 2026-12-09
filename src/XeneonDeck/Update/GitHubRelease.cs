using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XeneonDeck.Update;

/// <summary>
/// Neueste Version auf GitHub, wie sie die Releases-API liefert. Nur vollstaendige Angaben zaehlen:
/// Asset mit dem Namen aus release.yml, Adresse unter den Releases dieses Repositorys und SHA-256 von GitHub.
/// Ablauf des Updates: docs/ARCHITECTURE.md#updates.
/// </summary>
internal sealed partial record GitHubRelease(Version Version, string Tag, Uri Download, string Sha256, long Size)
{
    public const string Repo = "TimLemx/xeneon-deck";
    public static Uri LatestApi { get; } = new($"https://api.github.com/repos/{Repo}/releases/latest");
    private const string DownloadPrefix = $"https://github.com/{Repo}/releases/download/";

    /// <summary>Antwort von /releases/latest lesen; null, wenn etwas fehlt oder nicht passt.</summary>
    public static GitHubRelease? Parse(JsonNode? release)
    {
        if (release is not JsonObject r || r["draft"].Bool() || r["prerelease"].Bool()) return null;
        var tag = r["tag_name"].Str();
        var text = tag?.StartsWith('v') == true ? tag[1..] : null;
        if (ParseVersion(text) is not { } version) return null;

        var name = $"XeneonDeck-{text}-win-x64.zip";
        var asset = (r["assets"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(a => a["name"].Str() == name);
        var url = asset?["browser_download_url"].Str();
        var digest = asset?["digest"].Str();
        var size = asset == null ? 0 : (long)asset["size"].Num();
        if (url == null || !url.StartsWith(DownloadPrefix + tag + "/", StringComparison.Ordinal)) return null;
        if (digest == null || Sha256Digest().Match(digest) is not { Success: true } m || size <= 0) return null;
        return new GitHubRelease(version, tag!, new Uri(url), m.Groups[1].Value.ToLowerInvariant(), size);
    }

    /// <summary>"1.2.3" (ohne Zusatz wie "-probe") als Version, sonst null.</summary>
    public static Version? ParseVersion(string? text) =>
        text != null && PlainVersion().IsMatch(text) && Version.TryParse(text, out var v) ? v : null;

    [GeneratedRegex(@"^\d{1,5}\.\d{1,5}\.\d{1,5}$")]
    private static partial Regex PlainVersion();

    [GeneratedRegex("^sha256:([0-9a-fA-F]{64})$")]
    private static partial Regex Sha256Digest();
}
