using System.Text.Json.Nodes;

namespace XeneonDeck.Integrations.Discord;

/// <summary>
/// Was alle Bereiche des Discord-Widgets gemeinsam benutzen: Leitung zum Client, Konto, angemeldeter Nutzer,
/// eine Sperre fuer den Zustand und die Aenderungsmeldung an die Oberflaeche.
/// </summary>
internal sealed class DiscordSession
{
    /// <summary>Text-Chat und neue Nachrichten in Textkanaelen (auf Wunsch, Schreiben kann RPC nicht).</summary>
    public const string ChatScope = "messages.read";
    /// <summary>Benachrichtigungen (Direktnachrichten, Erwaehnungen).</summary>
    public const string NotesScope = "rpc.notifications.read";

    private readonly SynchronizationContext _ui;
    private readonly CancellationTokenSource _life = new();
    private volatile bool _authenticated;

    public DiscordSession(SynchronizationContext ui)
    {
        _ui = ui;
        Account = new DiscordAccount(Gate);
    }

    /// <summary>Der Zustand aller Bereiche wird vom Lese-Thread und der Oberflaeche benutzt: nur darunter aendern.</summary>
    public object Gate { get; } = new();

    /// <summary>Abos abgleichen (Live-Belegung, Textkanaele): nie zwei Abgleiche gleichzeitig.</summary>
    public SemaphoreSlim SubLock { get; } = new(1, 1);

    public DiscordIpc Ipc { get; } = new();
    public DiscordAccount Account { get; }
    public CancellationToken Life => _life.Token;

    public bool Authenticated { get => _authenticated; set => _authenticated = value; }

    /// <summary>Angemeldeter Nutzer: id, name, avatar.</summary>
    public JsonObject? User { get; set; }
    public string? UserId => User?["id"].Str();

    public bool HasScope(string scope) => Account.HasScope(scope);
    public bool ChatAllowed => HasScope(ChatScope);

    public event Action? Changed;
    public void RaiseChanged() => _ui.Post(_ => Changed?.Invoke(), null);

    /// <summary>Auf dem UI-Thread ausfuehren (Fenster nach vorn, Programme starten).</summary>
    public void Post(Action action) => _ui.Post(_ => action(), null);

    public Task<JsonObject> Send(string cmd, string args, TimeSpan? timeout = null, string? evt = null) =>
        Ipc.Send(cmd, args, timeout, evt);

    public void Cancel() => _life.Cancel();
}
