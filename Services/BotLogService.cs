using Discord;
using Discord.WebSocket;

public class BotLogService
{
    private const int MessageLimit = 2000;
    private const int MessagesPerTick = 5;
    private const string Fence = "``";
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);

    private readonly DiscordSocketClient _client;
    private readonly DatabaseService _data;
    private string? _unsent;
    private bool _failing;

    public BotLogService(DiscordSocketClient client, DatabaseService data)
    {
        _client = client;
        _data = data;
    }

    public async Task RunAsync(CancellationToken stop)
    {
        using var timer = new PeriodicTimer(Interval);
        while (await timer.WaitForNextTickAsync(stop))
            await FlushAsync();
    }

    public async Task FlushAsync()
    {
        if (_data.GetChannel(ChannelRole.BotLog) is not { } channelId)
        {
            LogFeed.Clear();
            _unsent = null;
            return;
        }
        if (_client.GetChannel(channelId) is not IMessageChannel channel) return;

        for (var sent = 0; sent < MessagesPerTick; sent++)
        {
            var message = _unsent ?? NextMessage();
            if (message is null) return;
            try
            {
                await channel.SendMessageAsync(message, allowedMentions: AllowedMentions.None);
                _unsent = null;
                _failing = false;
            }
            catch (Exception ex)
            {
                _unsent = message;
                if (!_failing) Console.Error.WriteLine($"[BotLog] Could not post to the log channel: {ex.Message}");
                _failing = true;
                return;
            }
        }
    }

    public static string? NextMessage()
    {
        var dropped = LogFeed.TakeDropped();
        var notice = dropped > 0 ? Texts.Get("botLog.dropped", ("count", dropped)) + "\n" : "";
        var room = MessageLimit - notice.Length;
        var length = 0;
        var lines = LogFeed.Take(line =>
        {
            var size = Span(line, room).Length + 1;
            if (length > 0 && length + size > room) return false;
            length += size;
            return true;
        });
        var spans = lines.Where(line => !string.IsNullOrWhiteSpace(line)).Select(line => Span(line, room)).ToList();
        if (spans.Count == 0) return dropped > 0 ? notice.TrimEnd() : null;
        return notice + string.Join("\n", spans);
    }

    private static string Span(string line, int room)
    {
        if (string.IsNullOrWhiteSpace(line)) return "";
        var clean = line.Replace("``", "ˋˋ");
        if (clean.Length > room - Fence.Length * 2 - 2) clean = clean[..(room - Fence.Length * 2 - 3)] + "…";
        var padding = clean.StartsWith('`') || clean.EndsWith('`') ? " " : "";
        return $"{Fence}{padding}{clean}{padding}{Fence}";
    }
}
