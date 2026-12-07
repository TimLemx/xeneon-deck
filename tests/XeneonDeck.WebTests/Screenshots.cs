using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace XeneonDeck.WebTests;

/// <summary>
/// Bilder der Einstellungsseite fuer die Gestaltung, ohne die App und ohne echte Konfiguration:
///   dotnet run --project tests/XeneonDeck.WebTests -c Release -- --screenshots &lt;ordner&gt;
/// Spielt einen typischen Host-Zustand nach (zwei Seiten, Stapel, freier Bereich, eigenes und kaputtes Widget)
/// und speichert PNGs in mehreren Fenstergroessen und Auswahlzustaenden.
/// </summary>
internal static class Screenshots
{
    private const string Deck = "https://deck.xeneon.example";

    public static async Task RunAsync(Form form, WebView2 web, string temp, string outDir)
    {
        Directory.CreateDirectory(outDir);
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(temp, "profile"));
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(WebHost.Host, WebHost.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.AddWebResourceRequestedFilter("https://*." + WidgetCatalog.Domain + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = WebHost.WidgetResponse(env, new Uri(e.Request.Uri));
        core.Settings.AreDefaultScriptDialogsEnabled = false;

        // Antwort auf "ready": Zustand fuer die Einstellungen bzw. Konfiguration fuer die Shell
        JsonObject reply = State();
        core.WebMessageReceived += (_, e) =>
        {
            if (JsonNode.Parse(e.WebMessageAsJson)?["type"]?.ToString() == "ready")
                core.PostWebMessageAsJson(reply.ToJsonString());
        };

        async Task Shot(string name, int w, int h, string? js = null, bool full = false)
        {
            form.ClientSize = new Size(w, h);
            await core.ExecuteScriptAsync("window.scrollTo(0,0)");
            if (js != null) await core.ExecuteScriptAsync(js);
            await Task.Delay(400);
            if (full)
            {
                var sh = int.Parse(Unwrap(await core.ExecuteScriptAsync("String(document.documentElement.scrollHeight)")));
                form.ClientSize = new Size(w, Math.Min(sh, 4000));
                await Task.Delay(400);
            }
            using var file = File.Create(Path.Combine(outDir, name + ".png"));
            await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Png, file);
            Console.WriteLine("Bild: " + file.Name);
        }

        await Navigate(core, Deck + "/settings/index.html");
        await Task.Delay(1500);
        // Element in der Liste waehlen (nicht in der Vorschau: die reagiert auf pointerdown, nicht auf click)
        const string clickItem = "document.querySelector('#items [data-id=\"{0}\"]')?.click()";
        const string view = "document.querySelector('#tabs [data-view=\"{0}\"]')?.click()";
        await Shot("1-start", 1500, 940);
        await Shot("2-uhr-voll", 1500, 940, string.Format(clickItem, "clock-1"), full: true);
        await Shot("3-spotify-voll", 1500, 940, string.Format(clickItem, "sp-1"), full: true);
        await Shot("3-twitch-im-stapel", 1500, 940, string.Format(clickItem, "tw-1"));
        await Shot("4-menue", 1500, 940, "document.getElementById('btnAdd').click()");
        await Shot("5-allgemein-voll", 1500, 940, "document.body.click();" + string.Format(view, "general"), full: true);
        await Shot("6-klein", 1000, 660, string.Format(view, "layout") + ";" + string.Format(clickItem, "clock-1"));
        await Shot("6-klein-voll", 1000, 660, full: true);
        await Shot("7-allgemein-klein-voll", 1000, 660, string.Format(view, "general"), full: true);

        // System-Monitor in mehreren Kachelgroessen, mit echten Messwerten dieses Rechners
        reply = SysmonShell();
        form.ClientSize = new Size(2560, 720);
        await Navigate(core, Deck + "/shell/index.html");
        await Task.Delay(1500);
        using (var sampler = new SystemSampler())
        {
            for (var i = 0; i < 12; i++)
            {
                var sample = sampler.Sample();
                var native = new JsonObject();
                foreach (var id in new[] { "sm-gross", "sm-breit", "sm-drei", "sm-hoch", "sm-mini", "sm-platten" })
                    native[id] = new JsonObject { ["sysmon"] = sample.DeepClone() };
                core.PostWebMessageAsJson(new JsonObject { ["type"] = "native", ["native"] = native }.ToJsonString());
                await Task.Delay(1000);
            }
        }
        await Shot("8-sysmon", 2560, 720);
    }

    /// <summary>Shell-Konfiguration: System-Monitore in typischen Groessen, mit 1 bis 5 Bereichen und Seiten (sm-mini).</summary>
    private static JsonObject SysmonShell() => new()
    {
        ["type"] = "config",
        ["config"] = JsonNode.Parse("""
            { "gap": 8, "radius": 18, "pages": 1, "background": "#20242c", "backgroundMode": "color", "widgets": [
              { "id": "sm-gross", "type": "sysmon", "x": 0, "y": 0, "w": 1280, "h": 720, "settings": { "sections": ["cpu", "gpu", "ram", "net", "disks"] } },
              { "id": "sm-breit", "type": "sysmon", "x": 1280, "y": 0, "w": 1280, "h": 240, "settings": {} },
              { "id": "sm-drei", "type": "sysmon", "x": 1280, "y": 240, "w": 640, "h": 480, "settings": { "sections": ["gpu", "cpu", "ram"] } },
              { "id": "sm-hoch", "type": "sysmon", "x": 1920, "y": 240, "w": 320, "h": 480, "settings": { "sections": ["ram", "cpu"] } },
              { "id": "sm-mini", "type": "sysmon", "x": 2240, "y": 240, "w": 320, "h": 240, "settings": {} },
              { "id": "sm-platten", "type": "sysmon", "x": 2240, "y": 480, "w": 320, "h": 240, "settings": { "sections": ["disks"] } } ] }
            """),
        ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["native"] = new JsonObject(),
    };

    /// <summary>Typischer Zustand wie TrayApp.PushStateToSettings.</summary>
    private static JsonObject State() => new()
    {
        ["type"] = "state",
        ["config"] = JsonNode.Parse("""
            { "gap": 8, "radius": 18, "grid": 80, "pages": 2, "display": "auto", "blockMouse": true, "mouseButton": true,
              "backgroundMode": "wallpaper", "backgroundDim": 20, "backgroundBlur": 12,
              "widgets": [
                { "id": "clock-1", "type": "clock", "x": 0, "y": 0, "w": 560, "h": 360, "settings": {} },
                { "id": "we-1", "type": "weather", "x": 0, "y": 360, "w": 560, "h": 360, "settings": {} },
                { "id": "sp-1", "type": "spotify", "x": 560, "y": 0, "w": 800, "h": 720, "settings": {} },
                { "id": "yt-1", "type": "youtube", "x": 1360, "y": 0, "w": 720, "h": 720, "settings": {} },
                { "id": "tw-1", "type": "twitch", "x": 1360, "y": 0, "w": 720, "h": 720, "stack": "yt-1", "settings": {} },
                { "id": "dc-1", "type": "discord", "x": 0, "y": 0, "w": 800, "h": 720, "page": 1, "settings": {} },
                { "id": "eigen-1", "type": "zz-eigen", "x": 800, "y": 0, "w": 640, "h": 720, "page": 1, "settings": {} } ],
              "reserved": [ { "id": "area-1", "name": "Stream Deck", "x": 2080, "y": 0, "w": 480, "h": 720 } ] }
            """),
        ["manifests"] = WidgetCatalog.Manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["screens"] = new JsonArray(
            new JsonObject { ["id"] = @"\\.\DISPLAY1", ["primary"] = true, ["x"] = 0, ["y"] = 0, ["w"] = 2560, ["h"] = 1440, ["looksLikeEdge"] = false },
            new JsonObject { ["id"] = @"\\.\DISPLAY2", ["primary"] = false, ["x"] = 0, ["y"] = 1440, ["w"] = 2560, ["h"] = 720, ["looksLikeEdge"] = true }),
        ["edgeScreen"] = @"\\.\DISPLAY2",
        ["autostart"] = true, ["taskbarAllDisplays"] = false, ["devMode"] = false,
        ["extensions"] = new JsonArray(new JsonObject { ["id"] = "abc", ["name"] = "uBlock Origin", ["hasOptions"] = true }),
        ["native"] = new JsonObject(), ["version"] = "0.2.0", ["redirectUri"] = "http://127.0.0.1:8888/callback",
        ["widgetFolder"] = WidgetCatalog.UserDir,
        ["userWidgets"] = new JsonArray("zz-eigen"),
        ["widgetProblems"] = new JsonArray(new JsonObject
        {
            ["folder"] = "x", ["name"] = "wetter-alt", ["user"] = true,
            ["reason"] = "Keine index.html im Ordner. Jedes Widget braucht eine index.html neben der widget.json.",
        }),
    };

    private static string Unwrap(string json) => JsonNode.Parse(json) is JsonValue v && v.TryGetValue<string>(out var s) ? s : json;

    private static Task Navigate(CoreWebView2 core, string url)
    {
        var done = new TaskCompletionSource();
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= Handler; done.TrySetResult(); }
        core.NavigationCompleted += Handler;
        core.Navigate(url);
        return done.Task;
    }
}
