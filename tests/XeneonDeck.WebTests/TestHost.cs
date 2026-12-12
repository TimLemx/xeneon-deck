using System.Text.Json.Nodes;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using XeneonDeck.Web;
using XeneonDeck.Widgets;

namespace XeneonDeck.WebTests;

/// <summary>
/// Spielt den Host nach: virtuelle Hosts wie WebHost, Nachrichten wie TrayApp/HostState. Sammelt, was Shell,
/// Widgets und Einstellungen an den Host schicken, und findet die Widget-Frames nach Origin.
/// </summary>
internal sealed class TestHost
{
    public const string Deck = "https://deck.xeneon.example";

    public required CoreWebView2 Core { get; init; }
    public required JsonObject Manifests { get; init; }
    public required JsonNode Config { get; init; }
    public List<string> HostMessages { get; } = [];
    public List<JsonObject> WidgetRequests { get; } = [];
    public List<JsonObject> SettingsMessages { get; } = [];
    /// <summary>Alles, was die Shell an den Host schickt (ausser im Einstellungs-Modus).</summary>
    public List<JsonObject> ShellMessages { get; } = [];
    public List<CoreWebView2Frame> Frames { get; } = [];
    /// <summary>Ab jetzt laeuft die Einstellungsseite statt der Shell (andere Antworten auf "ready").</summary>
    public bool SettingsMode { get; set; }
    private readonly Dictionary<string, CoreWebView2Frame> _byOrigin = [];

    public static async Task<TestHost> CreateAsync(WebView2 web, string temp)
    {
        var core = await ConnectAsync(web, temp);

        var manifests = WidgetCatalog.Manifests;
        var config = JsonNode.Parse("""
            { "gap": 0, "pages": 3, "widgets": [
              { "id": "yt-1", "type": "youtube", "x": 0, "y": 0, "w": 640, "h": 720, "settings": {} },
              { "id": "clock-1", "type": "clock", "x": 640, "y": 0, "w": 640, "h": 720, "settings": { "textColor": "#ff0000" } },
              { "id": "sp-1", "type": "spotify", "x": 1280, "y": 0, "w": 640, "h": 720, "settings": {} },
              { "id": "eigen-1", "type": "zz-eigen", "x": 1920, "y": 0, "w": 640, "h": 720, "settings": { "title": "Hallo Test" } },
              { "id": "sm-1", "type": "sysmon", "x": 0, "y": 0, "w": 1280, "h": 720, "page": 1, "settings": {} },
              { "id": "cal-1", "type": "calendar", "x": 1280, "y": 0, "w": 1280, "h": 720, "page": 1, "settings": { "calendars": ["b2-feiertage"] } },
              { "id": "dc-1", "type": "discord", "x": 0, "y": 0, "w": 960, "h": 720, "page": 2, "settings": {} } ] }
            """)!;
        var t = new TestHost { Core = core, Manifests = manifests, Config = config };
        core.WebMessageReceived += (_, e) => t.OnMessage(JsonNode.Parse(e.WebMessageAsJson)!.AsObject());
        core.FrameCreated += (_, e) => t.Frames.Add(e.Frame);
        return t;
    }

    /// <summary>WebView2 mit eigenem Profil im Testordner, Shell- und Widget-Origins wie WebHost.InitAsync.</summary>
    public static async Task<CoreWebView2> ConnectAsync(WebView2 web, string temp)
    {
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(temp, "profile"));
        await web.EnsureCoreWebView2Async(env);
        var core = web.CoreWebView2;
        core.SetVirtualHostNameToFolderMapping(WebHost.Host, WebHost.WebRoot, CoreWebView2HostResourceAccessKind.Allow);
        core.AddWebResourceRequestedFilter("https://*." + WidgetCatalog.Domain + "/*", CoreWebView2WebResourceContext.All);
        core.WebResourceRequested += (_, e) => e.Response = WebHost.WidgetResponse(env, new Uri(e.Request.Uri));
        return core;
    }

    private void OnMessage(JsonObject msg)
    {
        var type = msg["type"]?.ToString();
        HostMessages.Add(type ?? "");
        if (type == "widgetRequest") WidgetRequests.Add(msg);
        if (SettingsMode)
        {
            SettingsMessages.Add(msg);
            if (type == "ready") Core.PostWebMessageAsJson(SettingsState(Config, Manifests).ToJsonString());
            return;
        }
        ShellMessages.Add(msg);
        if (type == "ready")
            Core.PostWebMessageAsJson(new JsonObject
            {
                ["type"] = "config", ["config"] = Config.DeepClone(), ["manifests"] = Manifests.DeepClone(),
                ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 }, ["native"] = new JsonObject(),
            }.ToJsonString());
    }

    /// <summary>Frames der Widgets nach ihrer Origin einsammeln (nach dem Laden der Shell).</summary>
    public async Task FindFramesAsync()
    {
        _byOrigin.Clear();
        foreach (var f in Frames)
        {
            try { _byOrigin[await Eval(f, "location.origin")] = f; } catch { }
        }
    }

    public CoreWebView2Frame? Frame(string type) => _byOrigin.GetValueOrDefault(WidgetCatalog.OriginOf(type));

    /// <summary>Zustand wie HostState.ForSettings, mit einem eigenen und einem nicht geladenen Widget.</summary>
    internal static JsonObject SettingsState(JsonNode config, JsonObject manifests) => new()
    {
        ["type"] = "state", ["config"] = config.DeepClone(), ["manifests"] = manifests.DeepClone(),
        ["canvas"] = new JsonObject { ["width"] = 2560, ["height"] = 720 },
        ["screens"] = new JsonArray(), ["edgeScreen"] = null, ["extensions"] = new JsonArray(), ["native"] = new JsonObject(),
        ["version"] = "1.0.0", ["widgetFolder"] = WidgetCatalog.UserDir,
        ["update"] = new JsonObject { ["active"] = true, ["busy"] = false, ["text"] = "Aktuell (zuletzt gesucht um 12:00 Uhr).", ["latest"] = null },
        ["integrations"] = new JsonObject { ["spotify"] = new JsonObject { ["redirectUri"] = "http://127.0.0.1:8888/test-callback" } },
        ["userWidgets"] = new JsonArray("zz-eigen"),
        ["widgetProblems"] = new JsonArray(new JsonObject { ["folder"] = "x", ["name"] = "Kaputt", ["reason"] = "index.html fehlt.", ["user"] = true }),
    };

    public static async Task<string> Eval(CoreWebView2 core, string js) => Unwrap(await core.ExecuteScriptAsync(js));
    public static async Task<string> Eval(CoreWebView2Frame frame, string js) => Unwrap(await frame.ExecuteScriptAsync(js));
    private static string Unwrap(string json) => JsonNode.Parse(json) is JsonValue v && v.TryGetValue<string>(out var s) ? s : json;

    public static Task Navigate(CoreWebView2 core, string url)
    {
        var done = new TaskCompletionSource();
        void Handler(object? s, CoreWebView2NavigationCompletedEventArgs e) { core.NavigationCompleted -= Handler; done.TrySetResult(); }
        core.NavigationCompleted += Handler;
        core.Navigate(url);
        return done.Task;
    }
}
