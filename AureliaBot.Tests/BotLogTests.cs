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
    public void Lines_ArePostedInACodeBlock()
    {
        _feed.Write("first line\r\nsecond line\n");
        Assert.Equal("```\nfirst line\nsecond line\n```", BotLogService.NextMessage());
        Assert.Null(BotLogService.NextMessage());
    }

    [Fact]
    public void AnUnfinishedLine_WaitsForItsEnd()
    {
        _feed.Write("half");
        Assert.Null(BotLogService.NextMessage());
        _feed.Write(" a line\n");
        Assert.Equal("```\nhalf a line\n```", BotLogService.NextMessage());
    }

    [Fact]
    public void ManyLines_AreSplitIntoMessagesDiscordAccepts()
    {
        for (var i = 0; i < 300; i++) _feed.Write($"[Test] line {i} {new string('x', 40)}\n");
        var messages = new List<string>();
        while (BotLogService.NextMessage() is { } message) messages.Add(message);

        Assert.True(messages.Count > 1);
        Assert.All(messages, m => Assert.True(m.Length <= 2000));
        Assert.Equal(300, messages.Sum(m => m.Split('\n').Length - 2));
    }

    [Fact]
    public void ALongLine_IsCut_AndFencesInsideAreBroken()
    {
        _feed.Write("``` " + new string('y', 3000) + "\n");
        var message = BotLogService.NextMessage()!;
        Assert.True(message.Length <= 2000);
        Assert.Equal(2, message.Split("```").Length - 1);
        Assert.EndsWith("…\n```", message);
    }

    [Fact]
    public void LinesBeyondCapacity_AreDropped_WithANotice()
    {
        for (var i = 0; i < 2100; i++) _feed.Write($"line {i}\n");
        var first = BotLogService.NextMessage()!;
        Assert.StartsWith("⚠️ 100 ", first);
        Assert.Contains("\nline 100\n", first);
        Assert.True(first.Length <= 2000);
    }
}
