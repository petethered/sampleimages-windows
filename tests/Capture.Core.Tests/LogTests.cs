namespace Capture.Core.Tests;

public class LogTests
{
    [Fact]
    public void StringsAreRedactedByDefault() =>
        Assert.Equal("upload <private> for <private>", Log.Render("upload {Id} for {App}", ["abc", "Terminal"]));

    [Fact]
    public void PublicAndNumbersShow() =>
        Assert.Equal("12345 bytes, public.png", Log.Render("{N} bytes, {T}", [12345, Log.Public("public.png")]));

    [Fact]
    public void ExceptionsLogTheirTypeOnly() =>
        Assert.Equal("failed: HttpRequestException",
            Log.Render("failed: {E}", [new HttpRequestException("https://secret.example/a?t=token")]));

    [Fact]
    public void ThrownExceptionsNameWhereTheyWereThrown()
    {
        try { Thrower(); }
        catch (InvalidOperationException e) { Assert.Equal("InvalidOperationException at LogTests.Thrower", Log.Render("{E}", [e])); }
    }

    [Fact]
    public void InnermostCauseIsNamedToo()
    {
        try { try { Thrower(); } catch (InvalidOperationException inner) { throw new AggregateException("outer", inner); } }
        catch (AggregateException e) { Assert.StartsWith("AggregateException ← InvalidOperationException at LogTests.Thrower", Log.Render("{E}", [e])); }
    }

    static void Thrower() => throw new InvalidOperationException("C:\\Users\\secret\\path");

    [Fact]
    public void BoolsEnumsAndNullShow() =>
        Assert.Equal("True Friday null", Log.Render("{B} {D} {N}", [true, DayOfWeek.Friday, null]));

    [Fact]
    public void MissingArgumentsLeaveTheHole() =>
        Assert.Equal("a {B}", Log.Render("a {B}", []));

    [Fact]
    public void InfoWritesToTheSinkWithItsLevel()
    {
        var sink = new ListSink();
        var before = Log.Sink;
        Log.Sink = sink;
        try { Log.Info("hello {X}", "secret"); }
        finally { Log.Sink = before; }
        Assert.Contains((LogLevel.Info, "hello <private>"), sink.Lines);
    }

    sealed class ListSink : ILogSink
    {
        public List<(LogLevel, string)> Lines { get; } = [];
        public void Write(LogLevel level, string line) { lock (Lines) Lines.Add((level, line)); }
    }
}
