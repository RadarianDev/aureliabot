using System.Text;
using Discord;
using Discord.Interactions;

public enum HelpTopic { Basics, Parties, Campaigning, Opposition, Voting, Ministries, Elections }

public enum FactionRole { Government, Opposition, Independent }

public enum ReminderSetting
{
    [ChoiceDisplay("Default")] Default,
    [ChoiceDisplay("Off")] Off,
    [ChoiceDisplay("2 hours before")] TwoHours,
    [ChoiceDisplay("12 hours before")] TwelveHours,
    [ChoiceDisplay("24 hours before")] TwentyFourHours,
}

public static class FactionRoles
{
    public static FactionRole Of(DatabaseService data, Faction faction) => data.RoleOf(faction.UserId);
}

public class StatusModule : InteractionModuleBase<SocketInteractionContext>
{
    private readonly DatabaseService _data;
    private readonly ConstantsStore _constants;

    public StatusModule(DatabaseService data, ConstantsStore constants)
    {
        _data = data;
        _constants = constants;
    }

    [SlashCommand("me", "Your turn at a glance: what is pending and what you can do")]
    [RequireFaction]
    public async Task MeAsync(
        [Summary("reminders", "How long before each resolution to remind you of what is waiting on you")] ReminderSetting? reminders = null)
    {
        if (reminders is { } setting)
        {
            await SetRemindersAsync(setting);
            return;
        }
        var faction = _data.GetFaction(Context.User.Id)!;
        var state = _data.GetGameState();
        var party = faction.PartyId is { } partyId ? _data.GetParty(partyId) : null;
        var role = FactionRoles.Of(_data, faction);
        var outstanding = _data.Outstanding(faction.UserId, _constants.Current);

        var sb = new StringBuilder();
        sb.AppendLine($"## {Display.Faction(faction)}");
        sb.AppendLine(state.IsPreElection
            ? Texts.Get("me.statusPreElection", ("season", state.Label), ("when", Display.NextResolution(state)))
            : Texts.Get("me.status", ("season", state.Label), ("when", Display.NextResolution(state))));
        sb.AppendLine(Texts.Get("me.summary", ("popularity", Display.Number(faction.Popularity)),
            ("change", Standings.Change(faction.Popularity, _data.GetPopularityMarks().TryGetValue(faction.UserId, out var mark) ? mark : null)), ("seats", faction.Seats),
            ("party", party is null ? Display.Independent : Display.Party(party)), ("role", role.ToString().ToLowerInvariant())));
        if (state.SenateEstablished) sb.AppendLine(Texts.Get("me.senateSeats", ("seats", faction.SenateSeats)));
        sb.AppendLine(Texts.Get("me.prestige", ("prestige", Display.Number(faction.Prestige)), ("rank", Standings.PrestigeRank(_data, faction.UserId)), ("count", _data.GetActiveFactions().Count)));
        if (Display.RegionalPopularity(_data, _constants.Config, faction.UserId) is { } regional) sb.AppendLine(regional);
        if (_data.GetActiveAgenda(faction.UserId) is { } hand && _constants.Config.Agendas.Find(hand.AgendaId) is { } agenda)
            sb.AppendLine(Texts.Get("secretAgenda.me", ("agenda", agenda.Name), ("wishes", AgendaWording.Wishes(agenda))));
        if (_data.GetFutureAgendas().GetValueOrDefault(faction.UserId) is { } futureId && _constants.Config.Agendas.Find(futureId) is { } future)
            sb.AppendLine(Texts.Get("secretAgenda.meFuture", ("agenda", future.Name), ("wishes", AgendaWording.Wishes(future))));

        var buttons = new ComponentBuilder();
        var waiting = new List<string>();
        var row = 0;
        if (party is not null)
        {
            foreach (var request in _data.GetPendingJoinRequests().Where(r => r.PartyId == party.Id))
            {
                var answers = _data.GetJoinAnswers(request.Id);
                var mine = answers.TryGetValue(faction.UserId, out var accept)
                    ? (accept ? Texts.Get("me.youAccepted") : Texts.Get("me.youDeclined"))
                    : Texts.Get("me.notAnswered");
                waiting.Add(Texts.Get("me.application",
                    ("applicant", Display.Faction(_data, request.FactionId)), ("party", party.Name), ("answer", mine)));
                if (row < 5)
                {
                    buttons.WithButton(Texts.Get("me.acceptButton", ("request", request.Id)), $"join:accept:{request.Id}", ButtonStyle.Success, row: row);
                    buttons.WithButton(Texts.Get("me.declineButton", ("request", request.Id)),$"join:decline:{request.Id}", ButtonStyle.Danger, row: row);
                    row++;
                }
            }
        }
        foreach (var request in _data.GetPendingJoinRequests().Where(r => r.FactionId == faction.UserId))
            if (_data.GetParty(request.PartyId) is { } target)
                waiting.Add(Texts.Get("me.ownApplication", ("party", target.Name)));

        void VoteRow(Func<VoteChoice, string> id)
        {
            if (row >= 5) return;
            buttons.WithButton(AssemblyPublisher.ButtonLabel(VoteChoice.Yes), id(VoteChoice.Yes), ButtonStyle.Success, row: row);
            buttons.WithButton(AssemblyPublisher.ButtonLabel(VoteChoice.No), id(VoteChoice.No), ButtonStyle.Danger, row: row);
            buttons.WithButton(AssemblyPublisher.ButtonLabel(VoteChoice.Abstain), id(VoteChoice.Abstain), ButtonStyle.Secondary, row: row);
            row++;
        }

        void SingleButton(string label, string id, ButtonStyle style)
        {
            if (row >= 5) return;
            buttons.WithButton(label, id, style, row: row);
            row++;
        }

        void PartyLine(VoteSubject subject, long id)
        {
            if (_data.GetPartyFollowers(subject, id).TryGetValue(faction.UserId, out var line))
                waiting.Add(Texts.Get("me.partyLine", ("choice", AssemblyPublisher.ChoiceName(line))));
        }

        foreach (var cabinet in outstanding.CabinetVotes)
        {
            waiting.Add(Texts.Get("me.cabinetVote", ("chancellor", cabinet.ChancellorId is { } c ? Display.Faction(_data, c) : Texts.Get("me.unknownTarget"))));
            PartyLine(VoteSubject.Cabinet, cabinet.Id);
            VoteRow(choice => GovernmentPublisher.CabinetVoteButtonId(choice, cabinet.Id));
        }
        foreach (var reading in outstanding.Readings)
        {
            waiting.Add(Texts.Get("me.readingVote", ("bill", _data.GetBill(reading.BillId)?.Title ?? reading.BillId)));
            PartyLine(VoteSubject.Reading, reading.Id);
            VoteRow(choice => AssemblyPublisher.ReadingVoteButtonId(choice, reading.Id));
        }
        foreach (var motion in outstanding.Motions)
        {
            waiting.Add(Texts.Get("me.motionVote", ("tabler", Display.Faction(_data, motion.TablerId))));
            VoteRow(choice => AssemblyPublisher.MotionVoteButtonId(choice, motion.Id));
        }
        foreach (var motion in _data.GetCosignableMotions(faction.UserId))
        {
            waiting.Add(Texts.Get("me.motionCosign", ("tabler", Display.Faction(_data, motion.TablerId))));
            SingleButton(Texts.Get("me.cosignButton"), AssemblyPublisher.CosignButtonId(motion.Id), ButtonStyle.Danger);
        }
        foreach (var reading in _data.GetScheduledReadingsBy(faction.UserId))
        {
            waiting.Add(Texts.Get("me.scheduledBill", ("bill", _data.GetBill(reading.BillId)?.Title ?? reading.BillId)));
            SingleButton(Texts.Get("me.withdrawButton"), AssemblyPublisher.WithdrawButtonId(reading.Id), ButtonStyle.Secondary);
        }
        foreach (var question in outstanding.Questions)
        {
            waiting.Add(Texts.Get("me.questionToAnswer", ("ministry", question.Ministry.DisplayName()), ("asker", Display.Faction(_data, question.AskerId))));
            SingleButton(Texts.Get("me.answerButton"), GovernmentPublisher.AnswerButtonId(question.Id), ButtonStyle.Primary);
        }
        foreach (var awaiting in outstanding.Crises)
            waiting.Add(awaiting.Responded
                ? Texts.Get("me.crisisAnswered", ("crisis", awaiting.Crisis.Title), ("when", Display.NextResolution(state)))
                : Texts.Get("me.crisisAwaiting", ("crisis", awaiting.Crisis.Title), ("ministry", awaiting.Crisis.Ministry.DisplayName()), ("when", Display.NextResolution(state))));

        if (outstanding.Opposition is { } standing)
        {
            sb.AppendLine(standing.CanAct
                ? standing.CanProposeBill ? Texts.Get("me.oppositionFreeWithBill") : Texts.Get("me.oppositionFree")
                : Texts.Get("me.oppositionUsed"));
        }

        var pending = outstanding.PendingActions;
        if (pending.Count > 0)
        {
            var titles = _data.GetAllIssues().ToDictionary(i => i.Id, i => i.Title);
            sb.AppendLine();
            sb.AppendLine(Texts.Get("me.pendingActions", ("when", Display.NextResolution(state))));
            foreach (var action in pending)
            {
                var issue = titles.GetValueOrDefault(action.IssueId, action.IssueId);
                var text = action.Kind switch
                {
                    ActionKind.Campaign => action.OffProgramme
                        ? Texts.Get("me.campaignOff", ("stance", action.Stance?.DisplayName()), ("issue", issue))
                        : Texts.Get("me.campaign", ("stance", action.Stance?.DisplayName()), ("issue", issue)),
                    ActionKind.Attack => Texts.Get("me.attack",
                        ("target", action.TargetFactionId is { } t ? Display.Faction(_data, t) : Texts.Get("me.unknownTarget")), ("issue", issue)),
                    _ => Texts.Get("me.poll", ("issue", issue), ("province", Display.Province(_constants.Config, action.ProvinceId))),
                };
                sb.AppendLine($"- {text}");
                if (row < 5)
                {
                    buttons.WithButton(Texts.Get("me.cancelButton", ("kind", action.Kind.ToString().ToLowerInvariant())),$"action:cancel:{action.Id}", ButtonStyle.Secondary, row: row);
                    row++;
                }
            }
        }
        else
        {
            sb.AppendLine();
            sb.AppendLine(Texts.Get("me.noActions", ("count", CampaignModule.ActionsAllowed(_constants.Current, _data.GetGameState()))));
        }

        sb.AppendLine();
        if (waiting.Count > 0)
        {
            sb.AppendLine(Texts.Get("me.waiting"));
            foreach (var line in waiting) sb.AppendLine($"- {line}");
        }
        else
        {
            sb.AppendLine(Texts.Get("me.nothingWaiting"));
            sb.AppendLine(NextSteps(faction, state));
        }

        sb.AppendLine();
        sb.AppendLine(ReminderLine(_data.GetReminderLead(faction.UserId)));

        await RespondAsync(Display.Truncate(sb.ToString()), components: row > 0 ? buttons.Build() : null,
            ephemeral: true, allowedMentions: AllowedMentions.None);
    }

    private async Task SetRemindersAsync(ReminderSetting setting)
    {
        int? hours = setting switch
        {
            ReminderSetting.Off => 0,
            ReminderSetting.TwoHours => 2,
            ReminderSetting.TwelveHours => 12,
            ReminderSetting.TwentyFourHours => 24,
            _ => null,
        };
        _data.SetReminderLead(Context.User.Id, hours);
        await RespondAsync(ReminderLine(hours), ephemeral: true);
    }

    private string ReminderLine(int? hours) => hours switch
    {
        null => Texts.Get("me.reminders.default", ("hours", Display.Number(_constants.Current.Reminders.LeadHours))),
        0 => Texts.Get("me.reminders.off"),
        _ => Texts.Get("me.reminders.hours", ("hours", hours.Value)),
    };

    private static string NextSteps(Faction faction, GameState state)
    {
        if (faction.IsIndependent)
            return state.IsPreElection
                ? Texts.Get("me.independentPreElection")
                : Texts.Get("me.independent", ("preElection", GameCalendar.Label(state.PreElectionSeason, state.PreElectionYear)));
        return Texts.Get("me.member");
    }

    [SlashCommand("help", "Explain how part of the game works")]
    public async Task HelpAsync([Summary("topic", "What to explain")] HelpTopic topic = HelpTopic.Basics)
    {
        var c = _constants.Current;
        var text = topic switch
        {
            HelpTopic.Basics => Texts.Get("help.basics", ("preElectionDays", c.PreElectionDays)),
            HelpTopic.Parties => Texts.Get("help.parties", ("flipPenalty", Display.Number(c.Programme.FlipPenalty))),
            HelpTopic.Campaigning => Texts.Get("help.campaigning", ("actionsPerTurn", c.Campaign.ActionsPerTurn), ("actionsPerDay", c.Campaign.ActionsPerPreElectionDay)),
            HelpTopic.Opposition => Texts.Get("help.opposition"),
            HelpTopic.Voting => Texts.Get("help.voting"),
            HelpTopic.Ministries => Texts.Get("help.ministries"),
            HelpTopic.Elections => _data.GetGameState().SenateEstablished
                ? Texts.Get("help.electionsSenate", ("threshold", Display.Number(c.Election.Threshold * 100)), ("actionsPerDay", c.Senate.ActionsPerCampaignDay))
                : Texts.Get("help.elections"),
            _ => Texts.Get("help.unknown"),
        };
        await RespondAsync(text, ephemeral: true);
    }
}
