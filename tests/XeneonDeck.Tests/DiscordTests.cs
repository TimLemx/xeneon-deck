using System.Text.Json.Nodes;

namespace XeneonDeck.Tests;

public class DiscordTests
{
    [Fact]
    public void MapNote_Direktnachricht_und_Server()
    {
        var dm = DiscordService.MapNote(JsonNode.Parse("""
            { "channel_id": "777", "title": "Bob", "body": "Hallo", "icon_url": "https://cdn.discordapp.com/x.png",
              "message": { "id": "123", "author": { "id": "5" }, "timestamp": "2026-12-07T10:00:00Z" } }
            """)!.AsObject())!;
        Assert.Equal("123", dm["id"]!.GetValue<string>());
        Assert.True(dm["dm"]!.GetValue<bool>());
        Assert.Null(dm["guildId"]);
        Assert.Equal("Hallo", dm["body"]!.GetValue<string>());

        var guild = DiscordService.MapNote(JsonNode.Parse("""
            { "channel_id": "778", "title": "Anna (#chat, Server)", "message": { "id": "124", "guild_id": "900", "content": "@du schau mal" } }
            """)!.AsObject())!;
        Assert.False(guild["dm"]!.GetValue<bool>());
        Assert.Equal("900", guild["guildId"]!.GetValue<string>());
        Assert.Equal("@du schau mal", guild["body"]!.GetValue<string>());
    }

    [Fact]
    public void MapNote_ohne_gueltigen_Kanal_wird_verworfen()
    {
        Assert.Null(DiscordService.MapNote(null));
        Assert.Null(DiscordService.MapNote(JsonNode.Parse("""{ "title": "x" }""")!.AsObject()));
        Assert.Null(DiscordService.MapNote(JsonNode.Parse("""{ "channel_id": "1/../2" }""")!.AsObject()));
    }

    [Fact]
    public void MaxId_vergleicht_als_Zahl()
    {
        Assert.Equal("10000000000000000002", DiscordService.MaxId("9999999999999999999", "10000000000000000002"));
        Assert.Equal("200", DiscordService.MaxId("200", "100"));
        Assert.Equal("5", DiscordService.MaxId(null, "5"));
    }

    [Theory]
    [InlineData("@Mia - Discord", "Mia", null, null)]
    [InlineData("(3) @Tom - Discord", "Tom", null, null)]
    [InlineData("#allgemein | 🌸Gaming Lounge🌸 - Discord", null, "allgemein", "🌸Gaming Lounge🌸")]
    [InlineData("『🔉』Private Talk | Server | mit Strich - Discord", null, "『🔉』Private Talk", "Server | mit Strich")]
    [InlineData("Discord", null, null, null)]
    [InlineData("Freunde - Discord", null, null, null)]
    [InlineData("@Tom - Firefox", null, null, null)]
    public void ParseTitle_erkennt_Direktnachricht_und_Kanal(string title, string? dm, string? channel, string? guild)
    {
        var r = DiscordService.ParseTitle(title);
        Assert.Equal(dm, r.Dm);
        Assert.Equal(channel, r.Channel);
        Assert.Equal(guild, r.Guild);
    }

    [Fact]
    public void MentionsMe_Person_oder_alle()
    {
        Assert.True(DiscordService.MentionsMe(JsonNode.Parse("""{ "mentions": [{ "id": "1" }] }""")!.AsObject(), "1"));
        Assert.True(DiscordService.MentionsMe(JsonNode.Parse("""{ "mention_everyone": true, "mentions": [] }""")!.AsObject(), "1"));
        Assert.False(DiscordService.MentionsMe(JsonNode.Parse("""{ "mentions": [{ "id": "2" }] }""")!.AsObject(), "1"));
    }
}
