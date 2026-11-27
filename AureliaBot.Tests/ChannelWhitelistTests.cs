using Microsoft.Data.Sqlite;
using Xunit;

namespace AureliaBot.Tests;

public class ChannelWhitelistTests : IDisposable
{
    private const ulong Guild = 900;
    private const ulong Listed = 901;
    private const ulong Elsewhere = 902;
    private const ulong FactionChat = 903;
    private const ulong PartyChat = 904;
    private const ulong ForeignAffairs = 905;

    private readonly DatabaseFixture _fixture = new();
    private DatabaseService Db => _fixture.Db;

    public void Dispose() => _fixture.Dispose();

    public ChannelWhitelistTests()
    {
        using (var conn = new SqliteConnection(_fixture.ConnectionString))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO provinces (id, name, population, discontent) VALUES ('aurenten', 'Aurenten', 3, 3);";
            cmd.ExecuteNonQuery();
        }
        foreach (var id in new ulong[] { 1, 2, 3 })
            Db.CreateFaction(id, $"Faction {id}", "aurenten", 10);
        Db.SetFactionPrivateChannel(3, FactionChat);
        var party = Db.CreateParty("Liberal Union", "#ffcc00", null, [1, 2]).PartyId!.Value;
        Db.SetPartyDiscordIds(party, null, PartyChat, ForeignAffairs);
    }

    [Fact]
    public void AnEmptyWhitelist_AllowsEveryChannel() => Assert.True(Db.IsChannelAllowed(Guild, Elsewhere));

    [Fact]
    public void AWhitelist_AllowsItsChannels_AndEveryFactionAndPartyChat()
    {
        Db.AddWhitelistedChannel(Guild, Listed, 1);

        Assert.True(Db.IsChannelAllowed(Guild, Listed));
        Assert.True(Db.IsChannelAllowed(Guild, FactionChat));
        Assert.True(Db.IsChannelAllowed(Guild, PartyChat));
        Assert.True(Db.IsChannelAllowed(Guild, ForeignAffairs));
        Assert.False(Db.IsChannelAllowed(Guild, Elsewhere));
    }
}
