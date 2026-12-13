using static XeneonDeck.Core.Native;

namespace XeneonDeck.Core;

/// <summary>
/// Ein systemweites Tastenkuerzel (RegisterHotKey), das auch ausloest, wenn ein anderes Programm den Fokus hat.
/// Auf dem UI-Thread anlegen: dort kommt <see cref="Pressed"/> an.
/// </summary>
internal sealed class GlobalHotkey : NativeWindow, IDisposable
{
    private const int Id = 1;
    private static readonly IntPtr HWND_MESSAGE = new(-3);

    private string _wanted = "";
    private bool _registered;

    public GlobalHotkey() => CreateHandle(new CreateParams { Parent = HWND_MESSAGE });

    public event Action? Pressed;

    /// <summary>Kuerzel setzen, leer = keins. False, wenn Windows es nicht hergibt (meist von einem anderen Programm belegt).</summary>
    public bool Set(string combo)
    {
        var changed = combo != _wanted;
        if (!changed && _registered) return true;
        Unregister();
        _wanted = combo;
        if (combo.Length == 0) return true;
        _registered = TryParse(combo, out var modifiers, out var key) && RegisterHotKey(Handle, Id, modifiers | MOD_NOREPEAT, key);
        // Ein belegtes Kuerzel wird bei jedem Aufruf neu versucht, aber nur einmal protokolliert
        if (!_registered && changed) Log.Write($"Tastenkuerzel {combo} nicht verfuegbar");
        return _registered;
    }

    /// <summary>
    /// "Ctrl+Alt+D": mindestens zwei von Ctrl, Alt und Shift (sonst gingen Kuerzel wie Strg+C in allen Programmen
    /// verloren), dazu ein Buchstabe, eine Ziffer oder F1 bis F12.
    /// </summary>
    internal static bool TryParse(string combo, out uint modifiers, out uint key)
    {
        modifiers = key = 0;
        var parts = combo.Split('+');
        foreach (var part in parts[..^1])
        {
            uint m = part switch { "Ctrl" => MOD_CONTROL, "Alt" => MOD_ALT, "Shift" => MOD_SHIFT, _ => 0 };
            if (m == 0 || (modifiers & m) != 0) return false;
            modifiers |= m;
        }
        var name = parts[^1];
        if (name.Length == 1 && name[0] is (>= 'A' and <= 'Z') or (>= '0' and <= '9')) key = name[0];
        else if (name.StartsWith('F') && int.TryParse(name[1..], out var f) && f is >= 1 and <= 12 && name == "F" + f) key = (uint)Keys.F1 + (uint)f - 1;
        return key != 0 && parts.Length >= 3;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY) Pressed?.Invoke();
        else base.WndProc(ref m);
    }

    private void Unregister()
    {
        if (_registered) UnregisterHotKey(Handle, Id);
        _registered = false;
    }

    public void Dispose()
    {
        Unregister();
        DestroyHandle();
    }
}
