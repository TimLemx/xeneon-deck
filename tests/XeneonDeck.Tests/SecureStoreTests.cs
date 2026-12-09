using XeneonDeck.Config;

namespace XeneonDeck.Tests;

public class SecureStoreTests
{
    [Fact]
    public void ProtectUnprotect_Rundlauf()
    {
        var secret = SecureStore.Protect("geheim äöü 123");
        Assert.True(SecureStore.IsProtected(secret));
        Assert.DoesNotContain("geheim", secret);
        Assert.Equal("geheim äöü 123", SecureStore.Unprotect(secret));
    }

    [Fact]
    public void Unprotect_KlartextBleibt_KaputtesWirdNull()
    {
        Assert.Equal("klartext", SecureStore.Unprotect("klartext"));
        Assert.Null(SecureStore.Unprotect("dpapi:AAAA"));
    }

    [Fact]
    public void Datei_WirdVerschluesseltGeschriebenUndGelesen()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "token.json");
        SecureStore.WriteFile(file, """{"token":"abc"}""");
        Assert.DoesNotContain("abc", File.ReadAllText(file));
        Assert.Equal("""{"token":"abc"}""", SecureStore.ReadFile(file));
        Assert.Null(SecureStore.ReadFile(Path.Combine(dir.Path, "fehlt.json")));
    }
}
