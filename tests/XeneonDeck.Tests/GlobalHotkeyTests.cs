using XeneonDeck.Config;
using XeneonDeck.Core;

namespace XeneonDeck.Tests;

/// <summary>Nur das Lesen der Kuerzel: Registrieren wuerde sie dem ganzen System wegnehmen.</summary>
public class GlobalHotkeyTests
{
    [Theory]
    [InlineData("Ctrl+Alt+D", Native.MOD_CONTROL | Native.MOD_ALT, 'D')]
    [InlineData("Ctrl+Shift+7", Native.MOD_CONTROL | Native.MOD_SHIFT, '7')]
    [InlineData("Ctrl+Alt+Shift+F12", Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_SHIFT, 0x7B)]
    public void Gueltig(string combo, uint modifiers, uint key)
    {
        Assert.True(GlobalHotkey.TryParse(combo, out var m, out var k));
        Assert.Equal((modifiers, key), (m, k));
    }

    [Theory]
    [InlineData("")]
    [InlineData("D")]
    [InlineData("Ctrl+C")]          // naehme allen Programmen das Kopieren weg
    [InlineData("Ctrl+Ctrl+D")]
    [InlineData("Ctrl+Alt+")]
    [InlineData("Ctrl+Alt+d")]
    [InlineData("Ctrl+Alt+F13")]
    [InlineData("Ctrl+Alt+F01")]
    [InlineData("Strg+Alt+D")]
    public void Ungueltig(string combo) => Assert.False(GlobalHotkey.TryParse(combo, out _, out _));

    [Theory]
    [InlineData("""{ }""", "Ctrl+Alt+D")]
    [InlineData("""{ "mouseHotkey": "" }""", "")]                        // abgeschaltet
    [InlineData("""{ "mouseHotkey": "Ctrl+Shift+F9" }""", "Ctrl+Shift+F9")]
    [InlineData("""{ "mouseHotkey": "Ctrl+C" }""", "Ctrl+Alt+D")]
    [InlineData("""{ "mouseHotkey": 5 }""", "Ctrl+Alt+D")]
    public void Konfiguration_UngueltigesWirdZumStandard(string json, string expected)
    {
        using var dir = new TempDir();
        var store = new ConfigStore(dir.File("config.json", json));
        store.Load();
        Assert.Equal(expected, store.MouseHotkey);
    }
}
