using Xunit;

namespace AureliaBot.Tests;

public class ResolutionOrderTests : AssemblyTestBase
{
    private const string Dock = """
        id: dock
        title: The Carden Dock Strike
        ministry: CommerceLabor
        province: north_arpal
        issue: labour
        answers:
          - lean: For
            label: Meet the strikers' demands
            price: 3
            text: The docks reopen within the week.
          - lean: Against
            label: Declare the strike unlawful
            text: The strike collapses.
        default:
          text: The strike drags on unanswered.
        """;

    public ResolutionOrderTests()
    {
        Db.SaveTemplate("dock", TemplateKind.Crisis, Dock);
        Db.SetTemplateStatus("dock", TemplateStatus.Ready);
    }

    private Crisis PostDock()
    {
        Assert.Empty(Db.ApplyEffects([new Effect("crisis.dock", null)], Config, new EffectSource("test", "gm", "test")).Warnings);
        return Db.GetCrises(CrisisStatus.Live).Last();
    }

    private void SetPurse(Ministry ministry, decimal amount) =>
        Db.ApplyEffects([new Effect($"purse.{ministry}", (double)(amount - Db.GetPurseBalance(ministry)))], Config, new EffectSource("test", "gm", "test"));

    [Fact]
    public void AnAnswerGivenBeforeANewCabinetIsApproved_StillCounts_AndScoresWhoeverGaveIt()
    {
        var nomination = Db.Nominate(Chancellor, new Dictionary<Ministry, ulong>
        {
            [Ministry.Treasury] = Minister, [Ministry.War] = Opposer, [Ministry.Interior] = SecondOpposer, [Ministry.CommerceLabor] = Backbencher,
        }).Nomination!;
        foreach (var faction in new[] { Chancellor, Minister, Backbencher, Opposer, SecondOpposer })
            Db.CastCabinetVote(nomination.Id, faction, VoteChoice.Yes);
        Resolve();
        SetPurse(Ministry.CommerceLabor, 10);
        var crisis = PostDock();
        Assert.Null(Db.RespondToCrisis(crisis.Id, Chancellor, 1, "The Crown has spoken.").Refusal);

        var report = Resolve();

        Assert.True(Assert.Single(report.CabinetVotes).Approved);
        Assert.Equal(Backbencher, Db.GetSittingCabinet()!.HolderOf(Ministry.CommerceLabor));
        var outcome = Assert.Single(report.CrisisOutcomes);
        Assert.Equal(CrisisOutcome.Clean, outcome.Outcome);
        Assert.Equal(Chancellor, outcome.ResponsibleFactionId);
    }

    [Fact]
    public void ACrisisPostedByALaw_GivesTheMinisterTheWholeNextTurn()
    {
        AddBill("dock_inquiry", "labour", Lean.For, "crisis.dock");
        var reading = Propose(Chancellor, "dock_inquiry");
        Resolve();
        Vote(VoteSubject.Reading, reading.Id, Chancellor, VoteChoice.Yes);
        Vote(VoteSubject.Reading, reading.Id, Minister, VoteChoice.Yes);
        Vote(VoteSubject.Reading, reading.Id, Opposer, VoteChoice.Yes);

        var passed = Resolve();

        Assert.Single(passed.Laws);
        Assert.Empty(passed.CrisisOutcomes);
        var crisis = Assert.Single(Db.GetCrises(CrisisStatus.Live));
        Assert.Equal(Db.GetGameState().ResolutionNumber + 1, crisis.DueResolution);
        Assert.Single(Resolve().CrisisOutcomes);
    }

    private ResolutionReport ResolveWinterWithDockAnswered(decimal leftover)
    {
        SeatCabinet(Chancellor, (Ministry.Treasury, Minister), (Ministry.CommerceLabor, Backbencher));
        Db.SaveGameState(Db.GetGameState() with { Season = Season.Winter });
        SetPurse(Ministry.CommerceLabor, leftover);
        var crisis = PostDock();
        Assert.Null(Db.RespondToCrisis(crisis.Id, Backbencher, 1, "The Crown has spoken.").Refusal);
        return Resolve();
    }

    private decimal NewAllocation(Ministry ministry) => Db.GetAllocation(Db.GetGameState().Year)[ministry];

    [Fact]
    public void AtTheEndOfWinter_ACrisisSpendsLastYearsLeftoverFirst_ThenTheNewAllocation()
    {
        var report = ResolveWinterWithDockAnswered(leftover: 1);

        Assert.Equal(CrisisOutcome.Clean, Assert.Single(report.CrisisOutcomes).Outcome);
        Assert.Equal(NewAllocation(Ministry.CommerceLabor) - 2, Db.GetPurseBalance(Ministry.CommerceLabor));
    }

    [Fact]
    public void AtTheEndOfWinter_OnlyTheLeftoverNotSpentThisTurn_GoesToTheReserve()
    {
        ResolveWinterWithDockAnswered(leftover: 10);

        Assert.Equal(NewAllocation(Ministry.CommerceLabor), Db.GetPurseBalance(Ministry.CommerceLabor));
    }
}
