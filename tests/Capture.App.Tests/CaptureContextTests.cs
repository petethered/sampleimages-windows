using Capture.App.Platform;

namespace Capture.App.Tests;

public class CaptureContextTests
{
    [Fact]
    public async Task NoFrontAppGivesEmpty()
    {
        var context = await new ContextReader().ReadAsync(null, CancellationToken.None);
        Assert.Null(context.App);
        Assert.Null(context.Window);
        Assert.Null(context.Url);
    }

    [Fact]
    public async Task AppAndWindowComeFromTheFrontApp()
    {
        var context = await new ContextReader().ReadAsync(new("msedge", "Microsoft Edge", "Docs"), CancellationToken.None);
        Assert.Equal("Microsoft Edge", context.App);
        Assert.Equal("Docs", context.Window);
        Assert.Null(context.Url);
    }

    [Fact]
    public async Task ProcessNameStandsInForAMissingProductName() =>
        Assert.Equal("someapp", (await new ContextReader().ReadAsync(new("someapp", null, null), CancellationToken.None)).App);

    [Fact]
    public void DescribesThisProcess()
    {
        var app = ContextReader.Describe(Environment.ProcessId, "a title");
        Assert.NotNull(app);
        Assert.False(string.IsNullOrEmpty(app.ProcessName));
        Assert.DoesNotContain(".exe", app.ProcessName);
        Assert.Equal("a title", app.WindowTitle);
    }

    [Fact] public void Run() => Assert.Skip("mac only: AppleScript runner");
    [Fact] public void Provider() => Assert.Skip("mac only: AppleScript provider");
    [Fact] public void SafariScript() => Assert.Skip("mac only: AppleScript");
    [Fact] public void ChromeScript() => Assert.Skip("mac only: AppleScript");
    [Fact] public void UnknownBrowserNil() => Assert.Skip("phase 2: browser address");
    [Fact] public void UrlOnlyForBrowsers() => Assert.Skip("phase 2: browser address");
    [Fact] public void BrowserURLRecorded() => Assert.Skip("phase 2: browser address");
    [Fact] public void RunnerTimeoutGivesNil() => Assert.Skip("phase 2: browser address timeout");
    [Fact] public void StuckRunnerStillTimesOut() => Assert.Skip("phase 2: browser address timeout");
    [Fact] public void NonURLOutputDropped() => Assert.Skip("phase 2: browser address");
    [Fact] public void OsascriptRunnerReturnsOutput() => Assert.Skip("mac only: osascript");
    [Fact] public void OsascriptRunnerKillsAtTimeout() => Assert.Skip("mac only: osascript");
}
