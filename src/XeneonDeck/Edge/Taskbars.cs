using static XeneonDeck.Core.Native;

namespace XeneonDeck.Edge;

/// <summary>
/// Ist "Taskleiste auf allen Anzeigen" an, kann die Taskleiste des Edge ueber dem Deck liegen: Windows schiebt sie
/// erst bei einem Fensterwechsel unter Vollbildfenster, beim Start also oft nicht. Dann selbst nach unten legen.
/// </summary>
internal static class Taskbars
{
    /// <summary>
    /// Legt Taskleisten im Bereich nach unten, die ueber dem Fenster liegen. Entscheidend ist die tatsaechliche
    /// Reihenfolge, nicht WS_EX_TOPMOST: nimmt Windows der Leiste nur dieses Flag, bleibt sie trotzdem obenauf.
    /// </summary>
    /// <param name="isTaskbar">Nur fuer Tests: was als Taskleiste gilt.</param>
    /// <returns>Anzahl der Leisten, die oben lagen.</returns>
    public static int LowerAbove(IntPtr window, Rectangle area, Func<IntPtr, bool>? isTaskbar = null)
    {
        isTaskbar ??= IsTaskbar;
        var above = new List<IntPtr>();
        // EnumWindows geht von oben nach unten: alles vor dem eigenen Fenster liegt darueber
        EnumWindows((h, _) =>
        {
            if (h == window) return false;
            if (IsWindowVisible(h) && isTaskbar(h) && GetWindowRect(h, out var r) &&
                area.IntersectsWith(Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom))) above.Add(h);
            return true;
        }, IntPtr.Zero);
        foreach (var h in above)
            SetWindowPos(h, HWND_BOTTOM, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
        return above.Count;
    }

    private static bool IsTaskbar(IntPtr h)
    {
        var cls = new System.Text.StringBuilder(64);
        GetClassName(h, cls, cls.Capacity);
        return cls.ToString() is "Shell_SecondaryTrayWnd" or "Shell_TrayWnd";   // zweite: Edge als Hauptbildschirm
    }
}
