namespace XeneonDeck.App;

internal static class Program
{
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool AllowSetForegroundWindow(int processId);

    private const string MutexName = @"Local\XeneonDeck.Instance";
    private const string ShowSettingsEvent = @"Local\XeneonDeck.ShowSettings";

    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, MutexName, out bool firstInstance);
        if (!firstInstance)
        {
            // Laeuft schon: dort die Einstellungen oeffnen und beenden.
            if (EventWaitHandle.TryOpenExisting(ShowSettingsEvent, out var signal))
            {
                // Diesem Start gehoert der Vordergrund: an die laufende Instanz weitergeben.
                AllowSetForegroundWindow(-1);
                signal.Set();
                signal.Dispose();
            }
            return;
        }

        using var showSettings = new EventWaitHandle(false, EventResetMode.AutoReset, ShowSettingsEvent);

        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => Log.Write("Unbehandelter Fehler: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write("Unbehandelter Fehler: " + e.ExceptionObject);
        // Fehler in Tasks, die mit "_ = ..." gestartet und nie abgewartet werden, sonst stillschweigend verloren
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Write("Unbeobachteter Fehler in einer Hintergrundaufgabe: " + e.Exception.Flatten().InnerException);
            e.SetObserved();
        };

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp(showSettings));
    }
}
