using Discord;
using Discord.Interactions;

public partial class GmModule
{
    [SlashCommand("dump", "Privately attach the current state and every kept snapshot as a text file, for balancing and bugfixing")]
    public async Task DumpAsync()
    {
        await DeferAsync(ephemeral: true);
        var dump = await _resolution.ExclusiveAsync(() => Task.FromResult(_snapshots.Dump()));
        using var stream = dump.Stream;
        _data.Log(LogKinds.GmOverride, "gm dump", $"Dumped the current state and {dump.Snapshots} snapshots.", Context.User.Id);
        await FollowupWithFileAsync(
            stream, 
            dump.FileName,
            dump.Zipped
                ? Texts.Get("gm.dump.zipped", ("count", dump.Snapshots))
                : Texts.Get("gm.dump.attached", ("count", dump.Snapshots)),
            ephemeral: true, allowedMentions: AllowedMentions.None
        );
    }
}
