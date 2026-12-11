using Xunit;

namespace AureliaBot.Tests;

public class SnapElectionEffectTests : AssemblyTestBase
{
    private static EffectSource Source => new("Chancellor Shot Dead", "event", "1");

    [Fact]
    public void TheElectionEffect_MakesTheNextSeasonThePreElection_WithACaretakerCabinet()
    {
        var result = Db.ApplyEffects(EffectParser.ParseText("election").Effects, Config, Source);

        Assert.Empty(result.Warnings);
        Assert.Single(result.Applied);
        Assert.Equal(CabinetStatus.Caretaker, Db.GetSittingCabinet()!.Status);
        var state = Db.GetGameState();
        Assert.Equal((Season.Autumn, 1850), (state.PreElectionSeason, state.PreElectionYear));
        Assert.False(state.IsPreElection);

        Assert.True(Resolve().PreElectionOpened);
        Assert.True(Db.GetGameState().IsPreElection);
    }

    [Fact]
    public void TheElectionEffect_IsSkipped_WhenThePreElectionIsAlreadyThatClose()
    {
        Db.SaveGameState(Db.GetGameState() with { PreElectionSeason = Season.Summer, PreElectionYear = 1850 });

        var result = Db.ApplyEffects(EffectParser.ParseText("election").Effects, Config, Source);

        Assert.Single(result.Warnings);
        Assert.Empty(result.Applied);
        Assert.Equal(CabinetStatus.Approved, Db.GetSittingCabinet()!.Status);
        Assert.Equal((Season.Summer, 1850), (Db.GetGameState().PreElectionSeason, Db.GetGameState().PreElectionYear));
    }

    [Fact]
    public void TheElectionEffect_ParsesFromYamlAsTrue_AndRefusesANumberOrId()
    {
        Assert.Empty(EffectParser.ParseText("election").Errors);
        Assert.NotEmpty(EffectParser.ParseText("election 2").Errors);
        Assert.NotEmpty(EffectParser.ParseText("election.now").Errors);
    }
}
