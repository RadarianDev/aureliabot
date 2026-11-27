using Xunit;

namespace AureliaBot.Tests;

public class BotLogTests : IDisposable
{
    private readonly LogFeed _feed = new(TextWriter.Null);

    public BotLogTests() => LogFeed.Clear();

    public void Dispose() => LogFeed.Clear();

    [Fact]
    public void NothingLogged_PostsNothing() => Assert.Null(BotLogService.NextMessage());

    [Fact]
    public void EachLine_IsItsOwnInlineCodeSpan()
    {
        _feed.Write("first line\r\n\nsecond line\n");
        Assert.Equal("``first line``\n``second line``",BotLogService.NextMessage());
        Assert.Null(BotLogService.NextMessage());
    }

    [Fact]
    public void AnUnfinishedLine_WaitsForItsEnd()
    {
        _feed.Write("half");
        Assert.Null(BotLogService.NextMessage());
        _feed.Write(" a line\n");
        Assert.Equal("``half a line``", BotLogService.NextMessage());
    }

    [Fact]
    public void ALineEndingInABacktick_IsPadded()
    {
        _feed.Write("set to `x`\n");
        Assert.Equal("`` set to `x` ``", BotLogService.NextMessage());
    }

    [Fact]
    public void SingleBackticks_StayAsTheyAre_AndDoubleOnesAreBroken()
    {
        _feed.Write("Config reloaded from `config`, ``x``.\n");
        Assert.Equal("``Config reloaded from `config`, ˋˋxˋˋ.``", BotLogService.NextMessage());
    }

    [Fact]
    public void ManyLines_AreSplitIntoMessagesDiscordAccepts()
    {
        for (var i = 0; i < 300; i++) _feed.Write($"[Test] line {i} {new string('x', 40)}\n");
        var messages = new List<string>();
        while (BotLogService.NextMessage() is { } message) messages.Add(message);

        Assert.True(messages.Count > 1);
        Assert.All(messages, m => Assert.True(m.Length <= 2000));
        Assert.Equal(300, messages.Sum(m => m.Split('\n').Length));
    }

    [Fact]
    public void ALongLine_IsCut()
    {
        _feed.Write(new string('y', 3000) + "\n");
        var message = BotLogService.NextMessage()!;
        Assert.True(message.Length <= 2000);
        Assert.EndsWith("…``", message);
    }

    [Fact]
    public void LinesBeyondCapacity_AreDropped_WithANotice()
    {
        for (var i = 0; i < 2100; i++) _feed.Write($"line {i}\n");
        var first = BotLogService.NextMessage()!;
        Assert.StartsWith("⚠️ 100 ", first);
        Assert.Contains("\n``line 100``\n", first);
        Assert.True(first.Length <= 2000);
    }
}
