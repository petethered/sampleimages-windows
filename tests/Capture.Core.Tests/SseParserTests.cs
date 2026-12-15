using Capture.Core.Realtime;

namespace Capture.Core.Tests;

public class SseParserTests
{
    static List<SseMessage> Feed(params string[] lines)
    {
        var parser = new SseParser();
        return [.. lines.Select(parser.Feed).OfType<SseMessage>()];
    }

    [Fact]
    public void ParsesMessageWithId() =>
        Assert.Equal([new SseMessage("abc", "message", """{"type":"capture.created"}""")],
            Feed("id: abc", "event: message", """data: {"type":"capture.created"}""", ""));

    [Fact]
    public void DefaultsToMessageEvent() => Assert.Equal([new SseMessage(null, "message", "x")], Feed("data: x", ""));

    [Fact]
    public void IgnoresKeepaliveComments() => Assert.Empty(Feed(":keepalive", "", ":keepalive", ""));

    [Fact]
    public void JoinsMultiLineData() => Assert.Equal("one\ntwo", Feed("data: one", "data: two", "")[0].Data);

    [Fact]
    public void ErrorEventKeepsName() => Assert.Equal("error", Feed("event: error", """data: {"code":40142}""", "")[0].Event);

    [Fact]
    public void BlankLineWithoutDataEmitsNothing() => Assert.Empty(Feed("id: only-an-id", ""));

    [Fact]
    public void FieldStateResetsBetweenMessages() =>
        Assert.Equal(["error", "message"], Feed("event: error", "data: a", "", "data: b", "").Select(m => m.Event));

    [Fact]
    public void IdCarriesAcrossLaterMessagesUntilChanged() =>
        Assert.Equal(["1", "1"], Feed("id: 1", "data: a", "", "data: b", "").Select(m => m.Id));

    [Fact]
    public void FieldWithoutColonHasEmptyValue() => Assert.Equal([new SseMessage(null, "message", "")], Feed("data", ""));
}

public class RealtimeEventTests
{
    [Fact]
    public void ParsesCaptureEvents()
    {
        Assert.Equal(new RealtimeEvent(RealtimeEventKind.Deleted, "7fKq2ZxN9mWb4RtY"),
            RealtimeEvent.Parse("""{"type":"capture.deleted","publicId":"7fKq2ZxN9mWb4RtY"}"""));
        Assert.Equal(new RealtimeEvent(RealtimeEventKind.Settings, null), RealtimeEvent.Parse("""{"type":"settings.updated"}"""));
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("{}")]
    [InlineData("""{"type":"capture.created"}""")]
    [InlineData("""{"type":"capture.created","publicId":"../x"}""")]
    [InlineData("""{"type":"other","publicId":"7fKq2ZxN9mWb4RtY"}""")]
    [InlineData("""{"type":"capture.created","publicId":"7fKq2ZxN9mWb4RtÜ"}""")]
    [InlineData("[]")]
    public void RejectsBadEvents(string data) => Assert.Null(RealtimeEvent.Parse(data));
}
