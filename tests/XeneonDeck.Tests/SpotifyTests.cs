using XeneonDeck.Integrations.Spotify;


namespace XeneonDeck.Tests;

public class SpotifyTests
{
    [Theory]
    [InlineData("artist", "0OdUWJ0sBjDrqHygGUXeCF", "spotify:artist:0OdUWJ0sBjDrqHygGUXeCF")]
    [InlineData("show", "4rOoJ6Egrf8K2IrywzwOMk", "spotify:show:4rOoJ6Egrf8K2IrywzwOMk")]
    public void OpenUri_baut_Spotify_Link(string kind, string id, string expected) =>
        Assert.Equal(expected, SpotifyIntegration.OpenUri(kind, id));

    [Theory]
    [InlineData("artist", "0OdUWJ0sBjDrqHygGUXeC")]            // zu kurz
    [InlineData("artist", "0OdUWJ0sBjDrqHygGUXeCF1")]          // zu lang
    [InlineData("artist", "0OdUWJ0sBjDrqHygGUX/CF")]           // Sonderzeichen
    [InlineData("artist", "0OdUWJ0sBjDrqHygGUX&CF")]
    [InlineData("artist", "0OdUWJ0sBjDrqHygGUXäCF")]           // kein ASCII
    [InlineData("user", "0OdUWJ0sBjDrqHygGUXeCF")]             // unbekannte Art
    [InlineData("artist:x", "0OdUWJ0sBjDrqHygGUXeCF")]
    [InlineData(null, "0OdUWJ0sBjDrqHygGUXeCF")]
    [InlineData("artist", null)]
    public void OpenUri_lehnt_Unbekanntes_ab(string? kind, string? id) =>
        Assert.Null(SpotifyIntegration.OpenUri(kind, id));
}
