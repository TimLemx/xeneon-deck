using Microsoft.Web.WebView2.WinForms;
using XeneonDeck.Web;
using XeneonDeck.Widgets;

namespace XeneonDeck.WebTests;

/// <summary>
/// WebView2-Test: Shell, deck.js, Origin-Trennung der Widgets, eigene Widgets aus dem Benutzerordner und die
/// Einstellungsseite gegen einen nachgespielten Host (TestHost). Beruehrt weder die echte Konfiguration noch das
/// echte WebView2-Profil. Die Pruefungen stehen nach Bereichen in *Tests.cs.
/// </summary>
internal static class Program
{
    private static readonly List<string> Failures = [];

    public static void Check(bool ok, string what, string detail = "")
    {
        Console.WriteLine($"{(ok ? "OK    " : "FEHLER")} {what}{(ok || detail.Length == 0 ? "" : "  -> " + detail)}");
        if (!ok) Failures.Add(what);
    }

    [STAThread]
    private static int Main(string[] args)
    {
        var repo = FindRepo();
        var temp = Path.Combine(Path.GetTempPath(), "xeneon-deck-webtests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);

        // Ein eigenes Widget im (Test-)Benutzerordner, aus der Vorlage
        var user = Path.Combine(temp, "widgets");
        var own = Path.Combine(user, "zz-eigen");
        Directory.CreateDirectory(own);
        foreach (var f in Directory.GetFiles(Path.Combine(repo, "templates", "widget")))
            File.WriteAllText(Path.Combine(own, Path.GetFileName(f)), File.ReadAllText(f).Replace("__NAME__", "Eigenes"));

        WebHost.WebRoot = Path.Combine(repo, "web");
        WidgetCatalog.UserDir = user;

        // Notbremse: Haengt etwas (z. B. ein Dialog), nach 3 Minuten mit Fehler beenden statt ewig zu warten
        _ = Task.Delay(TimeSpan.FromMinutes(3)).ContinueWith(_ =>
        {
            Console.WriteLine("FEHLER Zeitueberschreitung: Test haengt (Dialog? Navigation?)");
            Environment.Exit(99);
        });
        Application.EnableVisualStyles();
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        var form = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(-4000, -4000, 2560, 720), ShowInTaskbar = false };
        var web = new WebView2 { Dock = DockStyle.Fill };
        form.Controls.Add(web);
        form.Shown += async (_, _) =>
        {
            try
            {
                if (args.Length == 2 && args[0] == "--screenshots") await Screenshots.RunAsync(form, web, temp, args[1]);
                else await Run(web, temp);
            }
            catch (Exception ex) { Check(false, "Testlauf", ex.ToString()); }
            form.Close();
        };
        Application.Run(form);

        try { Directory.Delete(temp, true); } catch { }
        Console.WriteLine(Failures.Count == 0 ? "Alle Pruefungen bestanden." : $"{Failures.Count} Pruefung(en) fehlgeschlagen.");
        return Failures.Count;
    }

    private static async Task Run(WebView2 web, string temp)
    {
        var t = await TestHost.CreateAsync(web, temp);
        Check(t.Manifests.ContainsKey("zz-eigen"), "Eigenes Widget aus dem Benutzerordner wird gefunden");
        if (!await ShellTests.RunAsync(t)) return;
        await OverviewTests.RunAsync(t);
        await HostDataTests.RunAsync(t);
        await DiscordTests.RunAsync(t);
        await IsolationTests.RunAsync(t);
        await StackTests.RunAsync(t);
        await PagerTests.RunAsync(t);
        await ClockTests.RunAsync(t);
        await SettingsTests.RunAsync(t);
        await LayoutTests.RunAsync(t);
    }

    private static string FindRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (dir.GetFiles("XeneonDeck.sln").Length > 0) return dir.FullName;
        throw new InvalidOperationException("XeneonDeck.sln nicht gefunden");
    }
}
