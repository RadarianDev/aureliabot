public partial class GmModule
{
    private string OpinionByProvince(ProvinceDefinition? only)
    {
        var snapshot = _data.LoadOpinionSnapshot(_constants.Config);
        var conditions = _data.GetProvinceConditions();
        var provinces = snapshot.Provinces.Where(p => only is null || p.Id == only.Id).ToList();
        var issues = _data.GetOpenIssues();
        var lines = new List<string>
        {
            only is null
                ? Texts.Get("gm.peek.opinion.header")
                : Texts.Get("gm.peek.opinion.headerProvince", ("province", only.Name)),
        };

        foreach (var issue in issues)
            AddIssueOpinion(lines, issue, provinces, snapshot, conditions);
        if (issues.Count == 0) lines.Add(Texts.Get("gm.peek.noIssues"));
        else lines.Add(Texts.Get("gm.peek.opinion.footer"));
        return string.Join("\n", lines);
    }

    private string OpinionOnIssue(Issue issue)
    {
        var snapshot = _data.LoadOpinionSnapshot(_constants.Config);
        var provinces = snapshot.Provinces.OrderByDescending(p => snapshot.Provincial(issue.Id, p.Id)).ToList();
        var lines = new List<string> { Texts.Get("gm.peek.opinion.headerIssue", ("issue", issue.Title)) };
        AddIssueOpinion(lines, issue, provinces, snapshot, _data.GetProvinceConditions());
        lines.Add(Texts.Get("gm.peek.opinion.footer"));
        return string.Join("\n", lines);
    }

    private void AddIssueOpinion(List<string> lines, Issue issue, IEnumerable<Province> provinces,
        OpinionSnapshot snapshot, IReadOnlyDictionary<string, List<string>> conditions)
    {
        var config = _constants.Config;
        lines.Add("");
        lines.Add(Texts.Get("gm.peek.opinion.issue",
            ("issue", issue.Title), ("base", SignedFixed(issue.Opinion)),
            ("national", SignedFixed(snapshot.National(issue.Id))), ("salience", Fixed(issue.Salience))));
        foreach (var province in provinces)
        {
            var biases = conditions.GetValueOrDefault(province.Id, [])
                .Select(id => (Id: id, Definition: config.Condition(id)))
                .Where(c => c.Definition is not null && c.Definition.BiasOn(issue.Id) != 0)
                .Select(c => Texts.Get("gm.peek.opinion.bias", ("condition", c.Definition!.Name), ("bias", SignedFixed(c.Definition.BiasOn(issue.Id)))))
                .ToList();
            var opinion = SignedFixed(snapshot.Provincial(issue.Id, province.Id));
            lines.Add(biases.Count == 0
                ? Texts.Get("gm.peek.opinion.provinceBase", ("province", province.Name), ("opinion", opinion))
                : Texts.Get("gm.peek.opinion.provinceBiased",
                    ("province", province.Name), ("opinion", opinion), ("biases", string.Join(" ", biases))));
        }
    }

    private string PendingActions()
    {
        var config = _constants.Config;
        var c = config.Constants;
        var preview = _data.PreviewActions(config);
        var plan = preview.Plan;
        var snapshot = preview.Snapshot;
        var fatigue = _data.GetCampaignFatigue();
        string Title(string issueId) => snapshot.Issue(issueId)?.Title ?? issueId;

        var lines = new List<string> { Texts.Get("gm.peek.actions.header"), Texts.Get("gm.peek.actions.caveat") };
        if (plan.Outcomes.Count == 0)
        {
            lines.Add(Texts.Get("gm.peek.actions.none"));
            return string.Join("\n", lines);
        }

        foreach (var group in plan.Outcomes.GroupBy(o => o.Action.FactionId))
        {
            lines.Add("");
            lines.Add(Texts.Get("gm.peek.actions.factionHeading", ("faction", Display.Faction(_data, group.Key))));
            foreach (var outcome in group)
                lines.Add(ActionLine(outcome, plan, snapshot, c, Title(outcome.Action.IssueId), fatigue));
        }

        lines.Add("");
        lines.Add(Texts.Get("gm.peek.actions.popularityHeading"));
        foreach (var delta in plan.PopularityDeltas.OrderBy(d => d.Change))
        {
            var before = _data.GetRegionalPopularity(delta.FactionId, c.Popularity).GetValueOrDefault(delta.ProvinceId);
            lines.Add(Texts.Get("gm.peek.actions.popularityLine",
                ("faction", Display.Faction(_data, delta.FactionId)), ("province", Display.Province(config, delta.ProvinceId)),
                ("before", Fixed(before)), ("change", SignedFixed(delta.Change)),
                ("after", Fixed(Math.Clamp(before + delta.Change, c.Popularity.Min, c.Popularity.Max)))));
        }
        if (plan.PopularityDeltas.Count == 0) lines.Add(Texts.Get("gm.peek.actions.noChange"));

        if (plan.SalienceRaises.Count > 0)
            lines.Add(Texts.Get("gm.peek.actions.salience",
                ("issues", string.Join(", ", plan.SalienceRaises.Select(Title))), ("raise", Fixed(c.Salience.CampaignRaise)),
                ("max", Fixed(c.Salience.Max))));
        return string.Join("\n", lines);
    }

    private static string KindName(ActionKind kind) => kind switch
    {
        ActionKind.Campaign => Texts.Get("gm.peek.actions.kind.campaign"),
        ActionKind.Attack => Texts.Get("gm.peek.actions.kind.attack"),
        _ => Texts.Get("gm.peek.actions.kind.poll"),
    };

    private string ActionLine(ActionOutcome outcome, ActionPlan plan, OpinionSnapshot snapshot, GameConstants c, string issue,
        IReadOnlyDictionary<(ulong FactionId, string ProvinceId, string IssueId), double> fatigue)
    {
        var action = outcome.Action;
        if (outcome.Fizzled)
            return Texts.Get("gm.peek.actions.fizzled", ("kind", KindName(action.Kind)), ("issue", issue), ("result", outcome.Result));

        var salience = snapshot.Salience(action.IssueId);
        var provinceId = action.ProvinceId ?? "";
        var province = Display.Province(_constants.Config, action.ProvinceId);
        var opinion = snapshot.Provincial(action.IssueId, provinceId);
        switch (action.Kind)
        {
            case ActionKind.Campaign:
            {
                var stance = action.Stance!.Value;
                var crowd = c.Campaign.Crowding ? ActionPlanner.Crowd(plan.StanceLogs, action, stance) : 1;
                var tired = fatigue.GetValueOrDefault((action.FactionId, provinceId, action.IssueId)) * c.Campaign.Fatigue.Fade;
                var multiplier = outcome.ActorChange > 0
                    ? Texts.Get("gm.peek.actions.campaignMultiplier",
                        ("multiplier", Fixed(Formulas.CampaignMultiplier(c.Campaign, tired, action.OffProgramme))))
                    : "";
                var line = Texts.Get("gm.peek.actions.campaign",
                    ("issue", issue), ("stance", stance.DisplayName()), ("province", province),
                    ("baseline", Fixed(c.Campaign.Baseline)),
                    ("factor", Fixed(c.Campaign.Factor)), ("score", SignedFixed(Formulas.StanceScore(stance, opinion, c.StrongStancePenalty))),
                    ("salience", Fixed(salience)), ("crowd", crowd), ("multiplier", multiplier), ("change", SignedFixed(outcome.ActorChange)),
                    ("opinion", SignedFixed(opinion)));
                line += outcome.ActorChange > 0
                    ? Texts.Get("gm.peek.actions.campaignWinning",
                        ("fresh", Fixed(c.Campaign.Fresh)), ("weight", Fixed(c.Campaign.Fatigue.Weight)), ("fatigue", Fixed(tired)))
                    : Texts.Get("gm.peek.actions.campaignLosing");
                return action.OffProgramme
                    ? line + Texts.Get("gm.peek.actions.offProgramme", ("offProgramme", Fixed(c.Campaign.OffProgramme)))
                    : line;
            }
            case ActionKind.Attack:
            {
                var stance = outcome.TargetStance!.Value;
                var target = Display.Faction(_data, action.TargetFactionId!.Value);
                var score = SignedFixed(Formulas.StanceScore(stance, opinion, c.StrongStancePenalty));
                return outcome.Succeeded
                    ? Texts.Get("gm.peek.actions.attackHits",
                        ("target", target), ("stance", stance.DisplayName()), ("issue", issue), ("province", province), ("opinion", SignedFixed(opinion)),
                        ("score", score), ("factor", Fixed(c.Attack.Factor)), ("salience", Fixed(salience)), ("change", SignedFixed(outcome.TargetChange)))
                    : Texts.Get("gm.peek.actions.attackBackfires",
                        ("target", target), ("stance", stance.DisplayName()), ("issue", issue), ("province", province), ("opinion", SignedFixed(opinion)),
                        ("score", score), ("change", SignedFixed(outcome.ActorChange)));
            }
            default:
                return Texts.Get("gm.peek.actions.poll",
                    ("issue", issue), ("province", province), ("salience", Fixed(salience)),
                    ("opinionNoise", Fixed(c.Poll.OpinionNoise)), ("salienceNoise", Fixed(c.Poll.SalienceNoise)));
        }
    }
}
