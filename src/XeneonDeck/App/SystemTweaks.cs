using Microsoft.Win32;
using static XeneonDeck.Core.Native;

namespace XeneonDeck.App;

internal static class SystemTweaks
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunName = "XeneonDeck";
    private const string ExplorerAdvanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static bool Autostart
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunName) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value && Environment.ProcessPath is { } exe) key.SetValue(RunName, $"\"{exe}\"");
            else key.DeleteValue(RunName, false);
        }
    }

    /// <summary>
    /// Windows-Einstellung "Taskleiste auf allen Anzeigen anzeigen". Aus = Taskleiste nur auf dem
    /// Hauptbildschirm, also nicht auf dem Edge. null = nie gesetzt (Windows-Standard).
    /// </summary>
    public static bool? TaskbarOnAllDisplays
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(ExplorerAdvanced);
            return key?.GetValue("MMTaskbarEnabled") is int v ? v != 0 : null;
        }
        set
        {
            using (var key = Registry.CurrentUser.CreateSubKey(ExplorerAdvanced))
                key.SetValue("MMTaskbarEnabled", value == true ? 1 : 0, RegistryValueKind.DWord);
            // Explorer uebernimmt die Aenderung wie bei den Windows-Einstellungen ohne Neustart.
            SendMessageTimeout(HWND_BROADCAST, WM_SETTINGCHANGE, IntPtr.Zero, "TraySettings", 0x0002, 1000, out _);
        }
    }
}
