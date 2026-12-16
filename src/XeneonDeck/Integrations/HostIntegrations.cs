using XeneonDeck.Integrations.Calendar;
using XeneonDeck.Integrations.Discord;
using XeneonDeck.Integrations.Spotify;
using XeneonDeck.Integrations.StreamDeck;
using XeneonDeck.Integrations.Sysmon;
using XeneonDeck.Integrations.Twitch;
using XeneonDeck.Integrations.Window;

namespace XeneonDeck.Integrations;

/// <summary>Liste aller Host-Integrationen. Eine neue Integration hier eintragen (eine Datei je Integration).</summary>
internal static class HostIntegrations
{
    public static List<IHostIntegration> Create(IHostContext ctx) =>
    [
        new TwitchIntegration(ctx),
        new DiscordIntegration(ctx),
        new SpotifyIntegration(ctx),
        new StreamDeckIntegration(ctx),
        new WindowIntegration(ctx),
        new SysmonIntegration(ctx),
        new CalendarIntegration(ctx),
    ];
}
