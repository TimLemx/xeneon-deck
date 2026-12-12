using System.Drawing;
using System.Windows.Forms;
using XeneonDeck.Core;
using XeneonDeck.Edge;

namespace XeneonDeck.Tests;

public class TaskbarsTests
{
    private static readonly Rectangle Area = new(-4000, -4000, 300, 200);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]   // ohne TopMost-Flag, aber trotzdem obenauf: so blieb sie nach dem Hochfahren liegen
    public void TaskbarAboveTheDeckIsLowered(bool topMost)
    {
        using var deck = Window(Area);
        using var bar = Window(new Rectangle(-4000, -3850, 300, 50));
        Raise(bar, topMost);

        Assert.Equal(1, Lower(deck, bar));
        Assert.Equal(0, Lower(deck, bar));   // liegt jetzt darunter
    }

    [Fact]
    public void TaskbarOfAnotherScreenStays()
    {
        using var deck = Window(Area);
        using var bar = Window(new Rectangle(-3600, -3850, 300, 50));
        Raise(bar, topMost: true);

        Assert.Equal(0, Lower(deck, bar));
    }

    private static int Lower(Form deck, Form bar) => Taskbars.LowerAbove(deck.Handle, Area, h => h == bar.Handle);

    private static void Raise(Form f, bool topMost)
    {
        const uint flags = Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE;
        Native.SetWindowPos(f.Handle, Native.HWND_TOPMOST, 0, 0, 0, 0, flags);
        if (!topMost) Native.SetWindowPos(f.Handle, Native.HWND_NOTOPMOST, 0, 0, 0, 0, flags);
    }

    private static Form Window(Rectangle bounds)
    {
        var f = new QuietForm { FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual, Bounds = bounds, ShowInTaskbar = false };
        f.Show();
        return f;
    }

    private sealed class QuietForm : Form
    {
        protected override bool ShowWithoutActivation => true;
    }
}
