using Discord;
using Discord.Interactions;
using Microsoft.Extensions.DependencyInjection;

public class GmLiveCrisisAutocomplete : AutocompleteHandler
{
    public override Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext context, IAutocompleteInteraction autocompleteInteraction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = autocompleteInteraction.Data.Current.Value?.ToString() ?? "";
        var results = services.GetRequiredService<DatabaseService>().GetCrises(CrisisStatus.Live)
            .Select(c => (Crisis: c, Label: Choice(c)))
            .Where(x => x.Label.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(25)
            .Select(x => new AutocompleteResult(Display.Truncate(x.Label, 100), x.Crisis.Id.ToString()));
        return Task.FromResult(AutocompletionResult.FromSuccess(results));
    }

    public static string Choice(Crisis crisis) => crisis.ChosenAnswer is null
        ? Texts.Get("gmCrisis.autocomplete.awaiting", ("id", crisis.Id), ("crisis", crisis.Title), ("ministry", crisis.Ministry.DisplayName()))
        : Texts.Get("gmCrisis.autocomplete.answered", ("id", crisis.Id), ("crisis", crisis.Title), ("ministry", crisis.Ministry.DisplayName()));
}

public class ReadyCrisisTemplateAutocomplete : AutocompleteHandler
{
    public override Task<AutocompletionResult> GenerateSuggestionsAsync(
        IInteractionContext context, IAutocompleteInteraction autocompleteInteraction, IParameterInfo parameter, IServiceProvider services)
    {
        var typed = autocompleteInteraction.Data.Current.Value?.ToString() ?? "";
        var results = services.GetRequiredService<DatabaseService>().GetTemplates(TemplateKind.Crisis, TemplateStatus.Ready)
            .Where(t => t.Id.Contains(typed, StringComparison.OrdinalIgnoreCase))
            .Take(25)
            .Select(t => new AutocompleteResult(t.Id, t.Id));
        return Task.FromResult(AutocompletionResult.FromSuccess(results));
    }
}

public partial class GmModule
{
    [Group("crisis", "Post, withdraw, amend, reassign or extend live crises")]
    [RequireUserPermission(GuildPermission.ManageGuild)]
    public class CrisisGroup : InteractionModuleBase<SocketInteractionContext>
    {
        private const int MessageLimit = 1500;

        private readonly DatabaseService _data;
        private readonly Confirmations _confirmations;
        private readonly CrisisPublisher _crises;
        private readonly Publisher _publisher;
        private readonly ConstantsStore _constants;

        public CrisisGroup(DatabaseService data, Confirmations confirmations, CrisisPublisher crises, Publisher publisher, ConstantsStore constants)
        {
            _data = data;
            _confirmations = confirmations;
            _crises = crises;
            _publisher = publisher;
            _constants = constants;
        }

        [SlashCommand("post", "Post a crisis from a Ready template at once, due at the next resolution")]
        public async Task PostAsync(
            [Summary("template", "A Ready crisis template"), Autocomplete(typeof(ReadyCrisisTemplateAutocomplete))] string template)
        {
            await DeferAsync(ephemeral: true);
            var result = _data.ApplyEffects([new Effect($"crisis.{template.Trim()}", null)], _constants.Config,
                new EffectSource(Texts.Get("gm.royalAdjustment"), "gm crisis post", Context.User.Id.ToString(), LedgerKind.Adjustment));
            if (result.Report.NewCrises.FirstOrDefault() is not { } posted)
            {
                await FollowupAsync(Texts.Get("gmCrisis.postNow.failed", ("template", template), ("reason", string.Join(" ", result.Warnings))),
                    ephemeral: true, allowedMentions: AllowedMentions.None);
                return;
            }
            await _publisher.PublishStartedAsync(result.Report, "gm crisis post", false);
            var crisis = _data.GetCrisis(posted.CrisisId)!;
            var due = GovernmentPublisher.Deadline(_data.GetGameState(), crisis.DueResolution);
            var lines = new List<string> { Texts.Get("gmCrisis.postNow.done", ("crisis", crisis.Title), ("ministry", crisis.Ministry.DisplayName()), ("due", due)) };
            lines.AddRange(result.Report.Alerts.Select(a => Texts.Get("gm.warning", ("warning", a))));
            await FollowupAsync(string.Join("\n", lines), ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("reassign", "Hand a live crisis to another ministry; any answer already chosen is cleared")]
        public async Task ReassignAsync(
            [Summary("crisis", "A live crisis"), Autocomplete(typeof(GmLiveCrisisAutocomplete))] string crisis,
            [Summary("ministry", "The ministry to answer it; a vacant one passes it to the Chancellor")] CabinetMinistryChoice ministry)
        {
            if (!long.TryParse(crisis.Trim(), out var crisisId))
            {
                await RespondAsync(Texts.Get("gmCrisis.cancel.notLive"), ephemeral: true);
                return;
            }
            await DeferAsync(ephemeral: true);
            var result = _data.ReassignCrisis(crisisId, ministry.ToMinistry());
            if (result.Crisis is not { } moved)
            {
                await FollowupAsync(result.Refusal!, ephemeral: true, allowedMentions: AllowedMentions.None);
                return;
            }

            await _crises.RefreshPostAsync(moved.Id);
            var minister = _data.ResponsibleMinister(moved.Ministry);
            var due = GovernmentPublisher.Deadline(_data.GetGameState(), moved.DueResolution);
            if (result.PreviousMinister != minister)
                await _crises.TellAsync(result.PreviousMinister, Texts.Get("gmCrisis.private.reassignedAway", ("crisis", moved.Title)));
            await _crises.TellAsync(minister, Texts.Get("crisis.private.awaits", ("crisis", moved.Title), ("ministry", moved.Ministry.DisplayName()), ("due", due)));

            var lines = new List<string>
            {
                Texts.Get("gmCrisis.reassign.done", ("crisis", moved.Title), ("ministry", moved.Ministry.DisplayName()),
                    ("minister", minister is { } m ? Display.Faction(_data, m) : Texts.Get("cabinet.vacant"))),
            };
            if (result.HadAnswer) lines.Add(Texts.Get("gmCrisis.reassign.answerCleared"));
            await FollowupAsync(string.Join("\n", lines), ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("extend", "Give a live crisis more turns before it resolves")]
        public async Task ExtendAsync(
            [Summary("crisis", "A live crisis"), Autocomplete(typeof(GmLiveCrisisAutocomplete))] string crisis,
            [Summary("turns", "How many turns to add (default 1)"), MinValue(1), MaxValue(8)] int turns = 1)
        {
            if (!long.TryParse(crisis.Trim(), out var crisisId))
            {
                await RespondAsync(Texts.Get("gmCrisis.cancel.notLive"), ephemeral: true);
                return;
            }
            await DeferAsync(ephemeral: true);
            var result = _data.ExtendCrisis(crisisId, turns);
            if (result.Crisis is not { } extended)
            {
                await FollowupAsync(result.Refusal!, ephemeral: true, allowedMentions: AllowedMentions.None);
                return;
            }

            await _crises.RefreshPostAsync(extended.Id);
            var due = GovernmentPublisher.Deadline(_data.GetGameState(), extended.DueResolution);
            await _crises.TellAsync(_data.ResponsibleMinister(extended.Ministry), Texts.Get("gmCrisis.private.extended", ("crisis", extended.Title), ("due", due)));
            await FollowupAsync(Texts.Get("gmCrisis.extend.done", ("crisis", extended.Title), ("due", due)), ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("clear", "Clear the answer chosen for a live crisis, so its minister can answer again")]
        public async Task ClearAsync([Summary("crisis", "A live crisis"), Autocomplete(typeof(GmLiveCrisisAutocomplete))] string crisis)
        {
            if (!long.TryParse(crisis.Trim(), out var crisisId))
            {
                await RespondAsync(Texts.Get("gmCrisis.cancel.notLive"), ephemeral: true);
                return;
            }
            await DeferAsync(ephemeral: true);
            var result = _data.ClearCrisisAnswer(crisisId);
            if (result.Crisis is not { } cleared)
            {
                await FollowupAsync(result.Refusal!, ephemeral: true, allowedMentions: AllowedMentions.None);
                return;
            }

            var due = GovernmentPublisher.Deadline(_data.GetGameState(), cleared.DueResolution);
            await _crises.TellAsync(result.PreviousMinister, Texts.Get("gmCrisis.private.cleared", ("crisis", cleared.Title), ("due", due)));
            await FollowupAsync(Texts.Get("gmCrisis.clear.done", ("crisis", cleared.Title), ("due", due)), ephemeral: true, allowedMentions: AllowedMentions.None);
        }

        [SlashCommand("cancel", "Withdraw a live crisis, with an optional in-world message")]
        public async Task CancelAsync(
            [Summary("crisis", "A live crisis"), Autocomplete(typeof(GmLiveCrisisAutocomplete))] string crisis,
            [Summary("message", "An in-world note posted to #news with the withdrawal"), MaxLength(MessageLimit)] string? message = null)
        {
            if (!long.TryParse(crisis.Trim(), out var crisisId) || _data.GetCrisis(crisisId) is not { Status: CrisisStatus.Live } target)
            {
                await RespondAsync(Texts.Get("gmCrisis.cancel.notLive"), ephemeral: true);
                return;
            }

            var condemnations = _data.GetCondemnations(crisisId).Count;
            var lines = new List<string> { Texts.Get("gmCrisis.cancel.confirm", ("crisis", target.Title), ("ministry", target.Ministry.DisplayName())) };
            if (target.ChosenAnswer is not null) lines.Add(Texts.Get("gmCrisis.cancel.responded"));
            if (condemnations > 0) lines.Add(condemnations == 1
                ? Texts.Get("gmCrisis.cancel.refundOne")
                : Texts.Get("gmCrisis.cancel.refundMany", ("count", condemnations)));

            var components = _confirmations.Create(Context.User.Id, () => WithdrawAsync(crisisId, message), Texts.Get("gmCrisis.cancel.button"));
            await RespondAsync(string.Join("\n", lines), components: components, ephemeral: true);
        }

        private async Task<string> WithdrawAsync(long crisisId, string? message)
        {
            var result = _data.CancelCrisis(crisisId);
            if (result.Refusal is { } refusal) return refusal;
            await _crises.WithdrawAsync(result.Crisis!, message, "gm crisis cancel");
            return Texts.Get("gmCrisis.cancel.done", ("crisis", result.Crisis!.Title));
        }

        [SlashCommand("edit", "Edit a live crisis as YAML, until its minister responds")]
        public async Task EditAsync([Summary("crisis", "A live crisis"), Autocomplete(typeof(GmLiveCrisisAutocomplete))] string crisis)
        {
            if (!long.TryParse(crisis.Trim(), out var crisisId))
            {
                await RespondAsync(Texts.Get("gmCrisis.cancel.notLive"), ephemeral: true);
                return;
            }
            if (ContentRules.FindLiveCrisis(_data, crisisId, out var refusal) is not { } target)
            {
                await RespondAsync(refusal, ephemeral: true);
                return;
            }

            var yaml = TemplateCodec.Serialize(target.Current);
            if (yaml.Length > ContentRules.ModalLimit)
            {
                await RespondAsync(Texts.Get("gmCrisis.edit.tooLong", ("crisis", target.Current.Title), ("length", yaml.Length), ("limit", ContentRules.ModalLimit)),
                    ephemeral: true);
                return;
            }
            await RespondWithModalAsync(ContentModule.EditModal(ContentModule.CrisisEditMode, crisisId.ToString(),
                Texts.Get("gmCrisis.edit.title", ("crisis", target.Current.Title)), yaml));
        }
    }
}
