using System.Text;

public class ReminderService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMinutes(1);
    private const ulong GmReminderId = 0;

    private readonly DatabaseService _data;
    private readonly ConstantsStore _constants;
    private readonly Func<ulong, string, Task<bool>> _send;
    private readonly Func<string, Task> _alert;
    private readonly TimeProvider _time;

    public ReminderService(DatabaseService data, FactionChannelService factionChannels, ConstantsStore constants, AlertService alerts)
        : this(data, constants, (factionId, text) => factionChannels.SendAsync(factionId, text), alerts.PostAsync, TimeProvider.System)
    {
    }

    internal ReminderService(DatabaseService data, ConstantsStore constants, Func<ulong, string, Task<bool>> send, Func<string, Task> alert, TimeProvider time)
    {
        _data = data;
        _constants = constants;
        _send = send;
        _alert = alert;
        _time = time;
    }

    public async Task RunAsync(CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(PollInterval, _time);
        do
        {
            try
            {
                await TickAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Reminders] Tick failed: {ex}");
            }
        } while (await timer.WaitForNextTickAsync(cancellation));
    }

    internal async Task<int> TickAsync()
    {
        var state = _data.GetGameState();
        var now = _time.GetUtcNow();
        if (!state.Started || state.Paused || state.NextResolutionAt is not { } next || now >= next) return 0;

        var settings = _constants.Current.Reminders;
        var defaultLead = TimeSpan.FromHours(settings.LeadHours);
        var votesLead = TimeSpan.FromHours(settings.VotesClosingHours);
        var leads = _data.GetReminderLeads();
        var resolution = state.ResolutionNumber + 1;
        var sent = 0;
        foreach (var faction in _data.GetActiveFactions())
        {
            var lead = leads.TryGetValue(faction.UserId, out var hours) ? TimeSpan.FromHours(hours) : defaultLead;
            if (lead <= TimeSpan.Zero) continue;
            var reminded = now >= next - lead
                && _data.TryMarkReminderSent(faction.UserId, ReminderKind.Turn, resolution, now, next - lead)
                && MessageFor(faction, state) is { } message
                && await _send(faction.UserId, message);
            if (reminded) sent++;
            if (now >= next - votesLead
                && _data.TryMarkReminderSent(faction.UserId, ReminderKind.VotesClosing, resolution, now, next - votesLead)
                && !reminded
                && VotesClosingMessageFor(faction, state) is { } closing
                && await _send(faction.UserId, closing))
                sent++;
        }
        if (now >= next - defaultLead
            && _data.TryMarkReminderSent(GmReminderId, ReminderKind.Turn, resolution, now, next - defaultLead)
            && UnansweredCrisesAlert(resolution) is { } alert)
            await _alert(alert);
        return sent;
    }

    internal string? UnansweredCrisesAlert(long resolution)
    {
        var lines = _data.GetCrises(CrisisStatus.Live)
            .Where(c => c.DueResolution == resolution && c.ChosenAnswer is null)
            .Select(c => _data.ResponsibleMinister(c.Ministry) is { } minister
                ? Texts.Get("thresholds.crisisUnanswered", ("crisis", c.Title), ("minister", $"<@{minister}>"))
                : Texts.Get("thresholds.crisisNobody", ("crisis", c.Title), ("ministry", c.Ministry.DisplayName())))
            .ToList();
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    internal string? VotesClosingMessageFor(Faction faction, GameState state)
    {
        var resolution = state.ResolutionNumber + 1;
        var outstanding = _data.Outstanding(faction.UserId, _constants.Current);
        var lines = new List<string>();
        foreach (var cabinet in outstanding.CabinetVotes.Where(c => c.DueResolution is not { } due || due <= resolution))
            lines.Add(Texts.Get("me.cabinetVote",
                ("chancellor", cabinet.ChancellorId is { } c ? Display.Faction(_data, c) : Texts.Get("me.unknownTarget"))));
        foreach (var reading in outstanding.Readings.Where(r => r.DueResolution <= resolution))
            lines.Add(Texts.Get("me.readingVote", ("bill", _data.GetBill(reading.BillId)?.Title ?? reading.BillId)));
        foreach (var motion in outstanding.Motions.Where(m => m.DueResolution is not { } due || due <= resolution))
            lines.Add(Texts.Get("me.motionVote", ("tabler", Display.Faction(_data, motion.TablerId))));

        if (lines.Count == 0) return null;
        var sb = new StringBuilder();
        sb.AppendLine(Texts.Get("reminders.votesClosing", ("faction", Display.Faction(faction)), ("when", Display.NextResolution(state))));
        foreach (var line in lines) sb.AppendLine($"- {line}");
        return sb.ToString().TrimEnd();
    }

    internal string? MessageFor(Faction faction, GameState state)
    {
        var outstanding = _data.Outstanding(faction.UserId, _constants.Current);
        var lines = new List<string>();

        if (outstanding.CanCampaign && outstanding.UnusedActions > 0)
            lines.Add(outstanding.UnusedActions == 1
                ? Texts.Get("reminders.actionUnused")
                : Texts.Get("reminders.actionsUnused", ("count", outstanding.UnusedActions)));
        if (outstanding.Opposition is { CanAct: true })
            lines.Add(Texts.Get("reminders.opposition"));
        foreach (var cabinet in outstanding.CabinetVotes)
            lines.Add(Texts.Get("me.cabinetVote",
                ("chancellor", cabinet.ChancellorId is { } c ? Display.Faction(_data, c) : Texts.Get("me.unknownTarget"))));
        foreach (var reading in outstanding.Readings)
            lines.Add(Texts.Get("me.readingVote", ("bill", _data.GetBill(reading.BillId)?.Title ?? reading.BillId)));
        foreach (var motion in outstanding.Motions)
            lines.Add(Texts.Get("me.motionVote", ("tabler", Display.Faction(_data, motion.TablerId))));
        foreach (var question in outstanding.Questions)
            lines.Add(Texts.Get("me.questionToAnswer", ("ministry", question.Ministry.DisplayName()), ("asker", Display.Faction(_data, question.AskerId))));
        foreach (var awaiting in outstanding.UnansweredCrises)
            lines.Add(Texts.Get("me.crisisAwaiting",
                ("crisis", awaiting.Crisis.Title), ("ministry", awaiting.Crisis.Ministry.DisplayName()), ("when", Display.NextResolution(state))));

        if (lines.Count == 0) return null;
        var sb = new StringBuilder();
        sb.AppendLine(Texts.Get("reminders.heading", ("faction", Display.Faction(faction)), ("when", Display.NextResolution(state))));
        foreach (var line in lines) sb.AppendLine($"- {line}");
        return sb.ToString().TrimEnd();
    }
}
