using System.Text.Json.Nodes;
using XeneonDeck.Integrations.Discord;

namespace XeneonDeck.Tests;

public class DiscordTests
{
    [Fact]
    public void MapNote_Direktnachricht_und_Server()
    {
        var dm = Notifications.MapNote(JsonNode.Parse("""
            { "channel_id": "777", "title": "Bob", "body": "Hallo", "icon_url": "https://cdn.discordapp.com/x.png",
              "message": { "id": "123", "author": { "id": "5" }, "timestamp": "2026-12-07T10:00:00Z" } }
            """)!.AsObject())!;
        Assert.Equal("123", dm["id"]!.GetValue<string>());
        Assert.True(dm["dm"]!.GetValue<bool>());
        Assert.Null(dm["guildId"]);
        Assert.Equal("Hallo", dm["body"]!.GetValue<string>());

        var guild = Notifications.MapNote(JsonNode.Parse("""
            { "channel_id": "778", "title": "Anna (#chat, Server)", "message": { "id": "124", "guild_id": "900", "content": "@du schau mal" } }
            """)!.AsObject())!;
        Assert.False(guild["dm"]!.GetValue<bool>());
        Assert.Equal("900", guild["guildId"]!.GetValue<string>());
        Assert.Equal("@du schau mal", guild["body"]!.GetValue<string>());
    }

    [Fact]
    public void MapNote_ohne_gueltigen_Kanal_wird_verworfen()
    {
        Assert.Null(Notifications.MapNote(null));
        Assert.Null(Notifications.MapNote(JsonNode.Parse("""{ "title": "x" }""")!.AsObject()));
        Assert.Null(Notifications.MapNote(JsonNode.Parse("""{ "channel_id": "1/../2" }""")!.AsObject()));
    }

    [Fact]
    public void MaxId_vergleicht_als_Zahl()
    {
        Assert.Equal("10000000000000000002", DiscordFormat.MaxId("9999999999999999999", "10000000000000000002"));
        Assert.Equal("200", DiscordFormat.MaxId("200", "100"));
        Assert.Equal("5", DiscordFormat.MaxId(null, "5"));
    }

    [Theory]
    [InlineData("@Mia - Discord", "Mia", null, null, null)]
    [InlineData("(3) @Tom - Discord", "Tom", null, null, null)]
    [InlineData("#allgemein | 🌸Gaming Lounge🌸 - Discord", null, null, "allgemein", "🌸Gaming Lounge🌸")]
    [InlineData("『🔉』Private Talk | Server | mit Strich - Discord", null, null, "『🔉』Private Talk", "Server | mit Strich")]
    [InlineData("Discord", null, null, null, null)]
    [InlineData("Anna, Bob - Discord", null, "Anna, Bob", null, null)]
    [InlineData("(2) Spieleabend - Discord", null, "Spieleabend", null, null)]
    [InlineData("Freunde - Discord", null, "Freunde", null, null)]
    [InlineData("@Tom - Firefox", null, null, null, null)]
    public void ParseTitle_erkennt_Direktnachricht_und_Kanal(string title, string? dm, string? group, string? channel, string? guild)
    {
        var r = DiscordWindow.ParseTitle(title);
        Assert.Equal(dm, r.Dm);
        Assert.Equal(group, r.Group);
        Assert.Equal(channel, r.Channel);
        Assert.Equal(guild, r.Guild);
    }

    [Theory]
    [InlineData("""{ "dm": true, "title": "Anna (Anna, Bob)" }""", true)]
    [InlineData("""{ "dm": true, "title": "Anna", "channelName": "Anna, Bob" }""", true)]
    [InlineData("""{ "dm": true, "title": "Anna" }""", false)]
    [InlineData("""{ "dm": true, "title": "Anna (Anna, Bob, Tom)", "channelName": "" }""", false)]
    [InlineData("""{ "dm": false, "title": "Anna (Anna, Bob)" }""", false)]
    public void IsGroup_erkennt_Hinweis_der_offenen_Gruppe(string note, bool expected) =>
        Assert.Equal(expected, Notifications.IsGroup(JsonNode.Parse(note)!.AsObject(), "Anna, Bob"));

    [Fact]
    public void CheckVoicePref_setzt_nach_Zuruecksetzen_neu_und_respektiert_Aenderung_in_Discord()
    {
        var pref = JsonNode.Parse("""{ "volume": 60, "mute": false, "beforeVolume": 100, "beforeMute": false }""")!.AsObject();
        Assert.Equal(VoiceChannel.PrefAction.None, VoiceChannel.CheckVoicePref(pref, 60, false));     // Discord hat den Wert noch
        Assert.Equal(VoiceChannel.PrefAction.Apply, VoiceChannel.CheckVoicePref(pref, 100, false));   // zurueckgesetzt -> neu setzen
        Assert.Equal(VoiceChannel.PrefAction.Forget, VoiceChannel.CheckVoicePref(pref, 80, false));   // in Discord geaendert -> gilt
        Assert.Equal(VoiceChannel.PrefAction.Forget, VoiceChannel.CheckVoicePref(pref, 60, true));
    }

    [Fact]
    public void IsBlocked_nur_bei_true()
    {
        Assert.True(DiscordFormat.IsBlocked(JsonNode.Parse("""{ "blocked": true }""")!.AsObject()));
        Assert.False(DiscordFormat.IsBlocked(JsonNode.Parse("""{ "blocked": false }""")!.AsObject()));
        Assert.False(DiscordFormat.IsBlocked(JsonNode.Parse("""{ }""")!.AsObject()));
    }

    [Fact]
    public void MentionsMe_Person_oder_alle()
    {
        Assert.True(DiscordFormat.MentionsMe(JsonNode.Parse("""{ "mentions": [{ "id": "1" }] }""")!.AsObject(), "1"));
        Assert.True(DiscordFormat.MentionsMe(JsonNode.Parse("""{ "mention_everyone": true, "mentions": [] }""")!.AsObject(), "1"));
        Assert.False(DiscordFormat.MentionsMe(JsonNode.Parse("""{ "mentions": [{ "id": "2" }] }""")!.AsObject(), "1"));
    }
}
