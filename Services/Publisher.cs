using Discord;
using Discord.WebSocket;

public partial class Publisher
{
    private readonly DiscordSocketClient _client;
    private readonly DatabaseService _data;
    private readonly ConstantsStore _constants;
    private readonly FactionChannelService _factionChannels;
    private readonly ElectionPublisher _elections;
    private readonly AssemblyPublisher _assembly;
    private readonly GovernmentPublisher _government;
    private readonly CrisisPublisher _crises;
    private readonly ForcesPublisher _forces;
    private readonly ProjectPublisher _projects;

    public Publisher(
        DiscordSocketClient client, DatabaseService data, ConstantsStore constants, FactionChannelService factionChannels,
        ElectionPublisher elections, AssemblyPublisher assembly, GovernmentPublisher government, CrisisPublisher crises,
        ForcesPublisher forces, ProjectPublisher projects)
    {
        _client = client;
        _data = data;
        _constants = constants;
        _factionChannels = factionChannels;
        _elections = elections;
        _assembly = assembly;
        _government = government;
        _crises = crises;
        _forces = forces;
        _projects = projects;
    }

    public async Task PublishAsync(ResolutionReport report)
    {
        var source = $"resolution {report.ResolutionNumber}";
        var actionLines = ActionLines(report).ToList();

        if (report.CampaignDay)
        {
            var dispatch = new List<string> { Texts.Get("news.dispatches.header", ("season", GameCalendar.Label(report.FromSeason, report.FromYear))) };
            dispatch.Add(actionLines.Count == 0 ? Texts.Get("news.dispatches.quiet") : string.Join("\n", actionLines));
            await PostAsync(ChannelRole.CampaignLog, string.Join("\n", dispatch), source);
        }
        else
        {
            var news = new List<string> { SeasonHeader(report.ToSeason, report.ToYear) };
            news.Add(_data.GetGameState().NextResolutionAt is { } next
                ? Texts.Get("news.season.masthead", ("when", Display.When(next)))
                : Texts.Get("news.season.mastheadOpen"));
            if (report.PreElectionOpened)
                news.Add(Texts.Get("news.season.hustingsOpen"));
            if (report.SenateCampaignOpened)
                news.Add(Texts.Get("news.season.senateCampaignOpen"));
            news.AddRange(report.News);
            await PostAsync(ChannelRole.News, string.Join("\n", news), source);
            await PostYearlyChartsAsync(report, source);

            if (report.Election is { } election)
                await _elections.PublishAsync(election, source);
            if (report.AgendaReveals.Count > 0)
                await PostAsync(ChannelRole.News, Texts.Get("secretAgenda.reveal.heading") + "\n" + string.Join("\n",
                    report.AgendaReveals.Select(r => AgendaWording.Reveal(r, Display.Faction(_data, r.FactionId))))
                    + "\n\n" + Texts.Get("prestige.revealHeading") + "\n" + string.Join("\n", Standings.PrestigeLines(_data, compact: true)), source);
            if (report.SenateElection is { } senateElection)
                await _elections.PublishSenateAsync(senateElection, source);

            await PostEventsAsync(report, source);
            await _crises.PublishAsync(report, source);
            await _forces.PublishAsync(report, source);
            await _projects.PublishAsync(report, source);
            await _government.PublishAsync(report, source);
            await _assembly.PublishAsync(report, source);

            if (actionLines.Count > 0)
                await PostAsync(ChannelRole.CampaignLog,
                    Texts.Get("news.campaignLog.header", ("season", GameCalendar.Label(report.FromSeason, report.FromYear))) + "\n" + string.Join("\n", actionLines), source);
        }

        foreach (var (factionId, messages) in report.PrivateMessages)
        {
            try
            {
                await _factionChannels.SendAsync(factionId, string.Join("\n\n", messages));
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Publisher] Private report to {factionId} failed: {ex.Message}");
            }
        }

        await UpdateDashboardAsync();
    }

    private static string SeasonHeader(Season season, int year)
    {
        var label = ("season", (object)GameCalendar.Label(season, year));
        return season switch
        {
            Season.Spring => Texts.Get("news.season.header.spring", label),
            Season.Summer => Texts.Get("news.season.header.summer", label),
            Season.Autumn => Texts.Get("news.season.header.autumn", label),
            _ => Texts.Get("news.season.header.winter", label),
        };
    }

    public async Task PublishStartedAsync(ResolutionReport report, string source, bool announceProjects)
    {
        await _crises.PublishAsync(report, source);
        if (announceProjects) await _projects.PublishAsync(report, source);
    }

    public async Task PostEventsAsync(ResolutionReport report, string source)
    {
        if (report.FiredEvents.Count == 0) return;
        var names = Names(_data, _constants.Config);
        foreach (var fired in report.FiredEvents)
            await PostAsync(ChannelRole.News, EventPost(fired, names), source);
    }

    public async Task PostGmDigestAsync(ResolutionReport report, bool gameStart = false)
    {
        var text = GmDigest(report, gameStart, _data.GetGameState(), _constants.Config, id => Display.Faction(_data, id));
        var source = gameStart ? "gm start" : $"resolution {report.ResolutionNumber}";
        if (await PostAsync(ChannelRole.Gm, text, source) is null)
            foreach (var alert in report.Alerts)
                Console.WriteLine($"[Alert] {alert}");
    }

    public static string GmDigest(ResolutionReport report, bool gameStart, GameState state, GameConfig config, Func<ulong, string> factionName)
    {
        var lines = new List<string>
        {
            gameStart
                ? Texts.Get("digest.headerStart", ("season", GameCalendar.Label(report.ToSeason, report.ToYear)))
                : report.CampaignDay
                    ? Texts.Get("digest.headerCampaignDay", ("day", state.CampaignDaysRun), ("season", GameCalendar.Label(report.FromSeason, report.FromYear)))
                    : Texts.Get("digest.header", ("number", report.ResolutionNumber),
                        ("from", GameCalendar.Label(report.FromSeason, report.FromYear)), ("to", GameCalendar.Label(report.ToSeason, report.ToYear))),
        };
        if (!gameStart) lines.Add(Texts.Get("digest.seed", ("seed", report.Seed)));

        lines.Add(report.FiredEvents.Count == 0
            ? Texts.Get("digest.noEvents")
            : Texts.Get("digest.events", ("events", string.Join(", ", report.FiredEvents.Select(e => e.Title)))));

        if (!gameStart)
            lines.Add(Texts.Get("digest.actions",
                ("campaigns", report.Actions.Count(a => a.Kind == ActionKind.Campaign)),
                ("attacks", report.Actions.Count(a => a.Kind == ActionKind.Attack)),
                ("private", report.PrivateMessages.Values.Sum(m => m.Count))));

        if (report.Election is { } election)
        {
            var names = election.Parties.ToDictionary(p => p.Id, p => p.Name);
            lines.Add(Texts.Get("digest.election", ("term", election.TermNumber),
                ("seats", string.Join(", ", election.Result.PartySeats.OrderByDescending(kv => kv.Value)
                    .Select(kv => Texts.Get("digest.electionSeat", ("party", names.GetValueOrDefault(kv.Key, kv.Key.ToString())), ("seats", kv.Value)))))));
            foreach (var province in election.Result.Provinces)
                lines.Add(Texts.Get("digest.electionProvince",
                    ("province", config.Province(province.ProvinceId)?.Name ?? province.ProvinceId),
                    ("strengths", string.Join(", ", province.Strength.Where(kv => kv.Value > 0).OrderByDescending(kv => kv.Value)
                        .Select(kv => Texts.Get("digest.electionStrength", ("party", names.GetValueOrDefault(kv.Key, kv.Key.ToString())),
                            ("strength", kv.Value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture))))))));
        }

        if (report.SenateElection is { } senate)
        {
            var names = senate.Parties.ToDictionary(p => p.Id, p => p.Name);
            var seats = senate.Result.PartySeats.OrderByDescending(kv => kv.Value)
                .Select(kv => Texts.Get("digest.electionSeat", ("party", names.GetValueOrDefault(kv.Key, kv.Key.ToString())), ("seats", kv.Value)))
                .ToList();
            if (senate.Result.IndependentSeats > 0)
                seats.Add(Texts.Get("digest.electionSeat", ("party", Display.Independent), ("seats", senate.Result.IndependentSeats)));
            lines.Add(Texts.Get("digest.senateElection", ("seats", string.Join(", ", seats))));
        }

        foreach (var missed in report.MissedVotes)
            lines.Add(missed.Followed
                ? Texts.Get("digest.followedVote", ("faction", factionName(missed.FactionId)), ("vote", missed.Vote),
                    ("change", Display.Signed(missed.PopularityChange)))
                : Texts.Get("digest.missedVote", ("faction", factionName(missed.FactionId)), ("vote", missed.Vote),
                    ("change", Display.Signed(missed.PopularityChange))));

        foreach (var cancelled in report.ReadingsCancelled)
            lines.Add(Texts.Get("digest.readingCancelled", ("bill", cancelled.Title), ("reason", cancelled.Reason)));

        lines.Add(Texts.Get("digest.next", ("when", Display.NextResolution(state))));

        if (report.Alerts.Count > 0)
        {
            lines.Add("");
            lines.Add(Texts.Get("digest.attention"));
            lines.AddRange(report.Alerts.Select(a => Texts.Get("digest.alert", ("alert", a))));
        }
        return string.Join("\n", lines);
    }

    public string EventPost(FiredEventReport fired, EffectNames names) =>
        FormatEffectPost(fired.Title, [], fired.Text, EffectSummary.Lines(fired.Effects, names, _constants.Current.Display), Briefing.ForEffects(_data, fired.Effects));

    public static string FormatEvent(string title, string text, IReadOnlyList<string> effectLines) =>
        FormatEffectPost(title, [], text, effectLines);

    public static string FormatEffectPost(string? heading, IEnumerable<string> preamble, string? story, IReadOnlyList<string> effectLines, IReadOnlyList<string>? briefings = null)
    {
        var post = FormatEffectBody(heading, preamble, story, effectLines);
        return briefings is null or { Count: 0 } ? post : string.Join("\n\n", briefings.Prepend(post).Where(part => part.Length > 0));
    }

    private static string FormatEffectBody(string? heading, IEnumerable<string> preamble, string? story, IReadOnlyList<string> effectLines)
    {
        var top = new List<string>();
        if (!string.IsNullOrWhiteSpace(heading)) top.Add(Texts.Get("news.effectPost.heading", ("heading", heading)));
        var preambleLines = preamble.Where(line => !string.IsNullOrWhiteSpace(line)).ToList();
        top.AddRange(preambleLines);
        if (!string.IsNullOrWhiteSpace(story) && preambleLines.Count > 0) top.Add("");
        if (!string.IsNullOrWhiteSpace(story))
            top.Add(string.Join("\n" + Texts.Get("news.effectPost.storyBreak") + "\n",
                story.Split("\n\n", StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(paragraph => string.Join("\n", paragraph.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(line => Texts.Get("news.effectPost.story", ("text", line)))))));

        var post = string.Join("\n", top);
        if (effectLines.Count == 0) return post;
        var effects = Texts.Get("news.effectPost.effectsHeader") + "\n"
                      + string.Join("\n", effectLines.Select(line => Texts.Get("news.effectPost.effectLine", ("line", line))));
        return post.Length == 0 ? effects : post + "\n\n" + effects;
    }

    private IEnumerable<string> ActionLines(ResolutionReport report)
    {
        var titles = _data.GetAllIssues().ToDictionary(i => i.Id, i => i.Title);
        foreach (var action in report.Actions)
        {
            var actor = Display.Faction(_data, action.FactionId);
            var issue = titles.GetValueOrDefault(action.IssueId, action.IssueId);
            var province = Display.Province(_constants.Config, action.ProvinceId);
            switch (action.Kind)
            {
                case ActionKind.Campaign:
                    var stance = action.Stance?.DisplayName() ?? Texts.Get("news.action.noStance");
                    yield return Texts.Get("news.action.campaign", ("actor", actor), ("stance", stance), ("issue", issue), ("province", province),
                        ("offProgramme", action.OffProgramme ? Texts.Get("news.action.offProgramme") : ""),
                        ("change", Display.Signed(action.ActorPopularityChange)));
                    break;
                case ActionKind.Attack when action.TargetFactionId is { } targetId:
                    var target = Display.Faction(_data, targetId);
                    yield return action.AttackSucceeded
                        ? Texts.Get("news.action.attackLanded", ("actor", actor), ("target", target), ("issue", issue), ("province", province), ("change", Display.Signed(action.TargetPopularityChange)))
                        : Texts.Get("news.action.attackBackfired", ("actor", actor), ("target", target), ("issue", issue), ("province", province), ("change", Display.Signed(action.ActorPopularityChange)));
                    break;
            }
        }
    }

    public static EffectNames Names(DatabaseService data, GameConfig config)
    {
        var issues = data.GetAllIssues().ToDictionary(i => i.Id, i => i.Title);
        var templateTitles = new Dictionary<string, string>();
        var needsSite = new HashSet<string>();
        foreach (var row in data.GetTemplates())
        {
            try
            {
                if (TemplateCodec.Parse(row.Yaml, row.Id).Template is { } template)
                {
                    templateTitles[row.Id] = template.Title;
                    if (template is ProjectTemplate { NeedsSite: true }) needsSite.Add(row.Id);
                }
            }
            catch (Exception)
            {
                templateTitles[row.Id] = row.Id;
            }
        }

        string Template(string id) => templateTitles.GetValueOrDefault(id, id);
        string Issue(string id) => issues.TryGetValue(id, out var title) ? title : Template(id);

        return new EffectNames(
            Province: id => config.Province(id)?.Name ?? id,
            Issue: Issue,
            Condition: id => config.Condition(id)?.Name ?? id,
            Faction: id => ulong.TryParse(id, out var userId) ? Display.Faction(data, userId) : id,
            IssueTemplate: Template,
            BillTemplate: Template,
            ProjectTemplate: Template,
            CrisisTemplate: Template)
        {
            Party = id => long.TryParse(id, out var partyId) ? data.GetParty(partyId)?.Name ?? id : id,
            ProjectNeedsSite = needsSite.Contains,
        };
    }

    public const string DashboardMessageKey = "dashboard_message_id";

    public Embed BuildDashboard()
    {
        var state = _data.GetGameState();
        var parties = _data.GetAllParties();
        var factions = _data.GetActiveFactions();

        var calendar = Texts.Get("dashboard.calendar",
            ("label", state.Label),
            ("preElection", state.IsPreElection ? Texts.Get("dashboard.preElectionTag")
                : state.IsSenateCampaign ? Texts.Get("dashboard.senateCampaignTag")
                : ""),
            ("paused", state.Paused ? Texts.Get("dashboard.pausedTag") : ""),
            ("nextResolution", Display.NextResolution(state)),
            ("nextElection", GameCalendar.Label(state.PreElectionSeason, state.PreElectionYear)));

        var seatLines = SeatLines(parties, factions, f => f.Seats);

        var openIssues = _data.GetOpenIssues();

        var embed = new EmbedBuilder()
            .WithTitle(Texts.Get("dashboard.title", ("label", state.Label)))
            .WithColor(new Color(0xB8, 0x86, 0x0B))
            .AddField(Texts.Get("dashboard.calendarField"), calendar)
            .AddField(Texts.Get("dashboard.assemblyField", ("seats", state.Seats)), seatLines.Count == 0 ? Texts.Get("dashboard.noParties") : Display.Truncate(string.Join("\n", seatLines), 1024));

        if (state.SenateEstablished)
        {
            var senateLines = SeatLines(parties, factions, f => f.SenateSeats, skipEmpty: true);
            embed.AddField(Texts.Get("dashboard.senateField", ("seats", factions.Sum(f => f.SenateSeats))),
                senateLines.Count == 0 ? Texts.Get("dashboard.senateEmpty") : Display.Truncate(string.Join("\n", senateLines), 1024));
        }

        return embed
            .AddField(Texts.Get("dashboard.popularityField"), PopularityField())
            .AddField(Texts.Get("dashboard.prestigeField"), PrestigeField())
            .AddField(Texts.Get("dashboard.issuesField"), openIssues.Count == 0 ? Texts.Get("dashboard.noIssues") : Display.Truncate(string.Join("\n", openIssues.Select(i => i.Title)), 1024))
            .AddField(Texts.Get("dashboard.economyField"), EconomyField(state))
            .AddField(Texts.Get("dashboard.realmField"), RealmField(state))
            .AddField(Texts.Get("dashboard.crisesField"), _data.GetCrises(CrisisStatus.Live) is { Count: > 0 } crises
                ? Display.Truncate(string.Join("\n", crises.Select(c => Texts.Get("dashboard.crisisLine", ("crisis", c.Title), ("ministry", c.Ministry.DisplayName())))), 1024)
                : Texts.Get("dashboard.noCrises"))
            .WithFooter(Texts.Get("dashboard.footer"))
            .WithCurrentTimestamp()
            .Build();
    }

    public static List<string> SeatLines(IReadOnlyList<Party> parties, IReadOnlyList<Faction> factions, Func<Faction, long> seats, bool skipEmpty = false)
    {
        var lines = parties
            .Select(p => (Party: p, Members: factions.Where(f => f.PartyId == p.Id).ToList()))
            .Where(x => !skipEmpty || x.Members.Sum(seats) > 0)
            .OrderByDescending(x => x.Members.Sum(seats))
            .ThenBy(x => x.Party.Id)
            .Select(x => Texts.Get("dashboard.partyLine", ("party", Display.Party(x.Party)), ("seats", x.Members.Sum(seats)), ("members", x.Members.Count)))
            .ToList();
        var independents = factions.Where(f => f.IsIndependent && (!skipEmpty || seats(f) > 0)).ToList();
        if (independents.Count > 0)
            lines.Add(Texts.Get("dashboard.independentsLine", ("seats", independents.Sum(seats)), ("factions", independents.Count)));
        return lines;
    }

    private const int PrestigeShown = 5;

    private string PopularityField() =>
        FitField(Standings.Lines(_data, _constants.Config, compact: true), int.MaxValue,
            count => Texts.Get("dashboard.popularityMore", ("count", count)));

    private string PrestigeField() =>
        FitField(Standings.PrestigeLines(_data, compact: true), PrestigeShown,
            count => Texts.Get("dashboard.prestigeMore", ("count", count)));

    private static string FitField(List<string> lines, int limit, Func<int, string> more)
    {
        if (lines.Count == 0) return Texts.Get("dashboard.noFactions");
        var shown = new List<string>();
        foreach (var line in lines.Take(limit))
        {
            if (string.Join("\n", [.. shown, line, more(lines.Count - shown.Count - 1)]).Length > 1024) break;
            shown.Add(line);
        }
        if (shown.Count < lines.Count) shown.Add(more(lines.Count - shown.Count));
        return string.Join("\n", shown);
    }

    private string EconomyField(GameState state)
    {
        var lines = new List<string> { Texts.Get("dashboard.economy", ("economy", Display.Number(state.Economy)),
            ("rate", (state.TaxRate * 100).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)), ("reserve", Display.Crowns(state.Reserve))) };
        if (_data.GetFiscalYear(state.Year) is { } fiscal)
            lines.Add(Texts.Get("dashboard.budget", ("year", state.Year), ("budget", Display.Crowns(fiscal.Budget))));
        var balances = _data.GetPurseBalances();
        lines.Add(string.Join(" · ", GameEnumExtensions.CabinetMinistries.Select(m =>
            Texts.Get("dashboard.purse", ("ministry", m.DisplayName()), ("balance", Display.Crowns(balances.GetValueOrDefault(m)))))));
        return Display.Truncate(string.Join("\n", lines), 1024);
    }

    private string RealmField(GameState state)
    {
        var config = _constants.Config;
        var conditions = _data.GetProvinceConditions();
        var lines = new List<string> { Texts.Get("dashboard.favour", ("favour", Wording.Favour(state.Favour))) };
        foreach (var province in _data.GetProvinces())
        {
            var names = conditions.GetValueOrDefault(province.Id, []).Select(c => config.Condition(c)?.Name ?? c);
            lines.Add(Texts.Get("dashboard.province", ("province", province.Name), ("discontent", Wording.Discontent(province.Discontent)),
                ("conditions", string.Join(", ", names))));
        }
        return Display.Truncate(string.Join("\n", lines), 1024);
    }

    private const int EmbedCharacterLimit = 6000;

    private List<RenderedChart> DashboardCharts(Embed dashboard)
    {
        var charts = new List<RenderedChart>();
        var length = dashboard.Length;
        foreach (var (what, file) in new[] { (PublicChart.Economy, "economy.png"), (PublicChart.Money, "money.png"), (PublicChart.Popularity, "popularity.png") })
        {
            try
            {
                if (ChartRequests.Public(_data, what, null, file) is not { } chart) continue;
                if (length + chart.Embed.Length > EmbedCharacterLimit)
                {
                    chart.Dispose();
                    break;
                }
                length += chart.Embed.Length;
                charts.Add(chart);
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Publisher] Dashboard {what} chart failed: {ex.Message}");
            }
        }
        return charts;
    }

    public async Task RefreshScheduleAsync()
    {
        await UpdateDashboardAsync();
        foreach (var reading in _data.GetLiveReadings())
            await Refreshing(() => _assembly.RefreshReadingAsync(reading.Id));
        foreach (var motion in _data.GetMotions(NoConfidenceStatus.Gathering).Concat(_data.GetMotions(NoConfidenceStatus.Voting)))
            await Refreshing(() => _assembly.RefreshMotionAsync(motion.Id));
        foreach (var crisis in _data.GetCrises(CrisisStatus.Live))
            await Refreshing(() => _crises.RefreshPostAsync(crisis.Id));
        foreach (var cabinet in _data.GetCabinetsInVote())
            await Refreshing(() => _government.RefreshNominationAsync(cabinet.Id));
        foreach (var question in _data.GetOpenQuestions())
            await Refreshing(() => _government.RefreshQuestionAsync(question));
    }

    private static async Task Refreshing(Func<Task> refresh)
    {
        try { await refresh(); }
        catch (Exception ex) { Console.WriteLine($"[Publisher] Could not refresh a post after a schedule change: {ex.Message}"); }
    }

    public async Task UpdateDashboardAsync()
    {
        try
        {
            if (_data.GetChannel(ChannelRole.Dashboard) is not { } channelId || _client.GetChannel(channelId) is not ITextChannel channel)
                return;
            var embed = BuildDashboard();
            var charts = DashboardCharts(embed);
            try
            {
                var embeds = charts.Select(c => c.Embed).Prepend(embed).ToArray();
                var attachments = charts.Select(c => c.Attachment()).ToList();

                if (ulong.TryParse(_data.GetSetting(DashboardMessageKey), out var messageId)
                    && await channel.GetMessageAsync(messageId) is IUserMessage existing
                    && existing.Author.Id == _client.CurrentUser.Id)
                {
                    await existing.ModifyAsync(p => { p.Embeds = embeds; p.Attachments = attachments; p.Content = ""; });
                    if (!existing.IsPinned) await existing.PinAsync();
                    return;
                }

                var message = attachments.Count > 0
                    ? await channel.SendFilesAsync(attachments, embeds: embeds)
                    : await channel.SendMessageAsync(embeds: embeds);
                _data.SetSetting(DashboardMessageKey, message.Id.ToString());
                await message.PinAsync();
            }
            finally
            {
                foreach (var chart in charts) chart.Dispose();
            }
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[Publisher] Dashboard update failed: {ex.Message}");
        }
    }

    public async Task<IUserMessage?> PostAsync(ChannelRole role, string text, string source, Embed? embed = null, MessageComponent? components = null)
    {
        if (_data.GetPostingChannel(role) is not { } channelId || _client.GetChannel(channelId) is not IMessageChannel channel)
        {
            Console.WriteLine($"[Publisher] No {role} channel is set; skipped a post from {source}.");
            return null;
        }

        IUserMessage? first = null;
        foreach (var chunk in Chunk(text))
        {
            var message = await channel.SendMessageAsync(
                chunk,
                embed: first is null ? embed : null,
                components: first is null ? components : null,
                allowedMentions: AllowedMentions.None);
            _data.LogPost(channelId, message.Id, source);
            first ??= message;
        }
        return first;
    }

    public static IEnumerable<string> Chunk(string text, int limit = 2000)
    {
        if (text.Length <= limit)
        {
            yield return text;
            yield break;
        }

        var current = new System.Text.StringBuilder();
        foreach (var line in text.Split('\n'))
        {
            if (current.Length > 0 && current.Length + line.Length + 1 > limit)
            {
                yield return current.ToString();
                current.Clear();
            }
            var remaining = line;
            while (remaining.Length > limit)
            {
                yield return remaining[..limit];
                remaining = remaining[limit..];
            }
            if (current.Length > 0) current.Append('\n');
            current.Append(remaining);
        }
        if (current.Length > 0) yield return current.ToString();
    }
}
