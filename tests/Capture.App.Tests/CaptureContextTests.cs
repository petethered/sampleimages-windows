using Capture.App.Platform;
using Capture.Core.Inputs;

namespace Capture.App.Tests;

public class CaptureContextTests
{
    static readonly FrontApp Edge = new("msedge", "Microsoft Edge", "Docs", 0x1234);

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
        var app = ContextReader.Describe(Environment.ProcessId, "a title", 0x42);
        Assert.NotNull(app);
        Assert.False(string.IsNullOrEmpty(app.ProcessName));
        Assert.DoesNotContain(".exe", app.ProcessName);
        Assert.Equal("a title", app.WindowTitle);
        Assert.Equal(0x42, app.Window);
    }

    [Fact] public void SafariScript() => Assert.Skip("mac only: AppleScript");
    [Fact] public void ChromeScript() => Assert.Skip("mac only: AppleScript");

    [Fact]
    public void UnknownBrowserNil()
    {
        Assert.False(BrowserAddress.IsBrowser("notepad"));
        foreach (var name in new[] { "msedge", "chrome", "Firefox", "brave", "vivaldi", "opera", "arc" })
            Assert.True(BrowserAddress.IsBrowser(name), name);
    }

    [Fact]
    public async Task UrlOnlyForBrowsers()
    {
        var bar = new FakeAddressBar("https://example.com/page");
        var context = await Reader(bar).ReadAsync(new("WindowsTerminal", "Terminal", "ssh user@host", 0x99), CancellationToken.None);
        Assert.Equal(0, bar.Calls);
        Assert.Equal(new CaptureContext("Terminal", "ssh user@host", null), context);
    }

    [Fact]
    public async Task BrowserURLRecorded()
    {
        var bar = new FakeAddressBar("https://example.com/page\n");
        var context = await Reader(bar).ReadAsync(Edge, CancellationToken.None);
        Assert.Equal(1, bar.Calls);
        Assert.Equal(0x1234, bar.LastWindow);
        Assert.Equal("https://example.com/page", context.Url);
    }

    [Fact]
    public async Task RunnerTimeoutGivesNil()
    {
        var bar = new FakeAddressBar("https://example.com", TimeSpan.FromSeconds(5));
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var context = await Reader(bar, TimeSpan.FromMilliseconds(100)).ReadAsync(Edge, CancellationToken.None);
        Assert.Null(context.Url);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
        bar.Release();
    }

    [Fact]
    public async Task StuckRunnerStillTimesOut()
    {
        // Like a UI Automation call stuck in a hung browser: nothing can end it early.
        var bar = new FakeAddressBar("https://example.com", Timeout.InfiniteTimeSpan);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var context = await Reader(bar, TimeSpan.FromMilliseconds(100)).ReadAsync(Edge, CancellationToken.None);
        Assert.Null(context.Url);
        Assert.Equal("Microsoft Edge", context.App);
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
        bar.Release();
    }

    [Fact]
    public async Task NonURLOutputDropped()
    {
        foreach (var reply in new[] { "", "missing value", "file:///etc/passwd", "javascript:alert(1)", "search words", "bob@example.com" })
            Assert.True((await Reader(new FakeAddressBar(reply)).ReadAsync(Edge, CancellationToken.None)).Url is null, reply);
    }

    [Fact]
    public async Task SchemeLessAddressGetsHttps() =>
        Assert.Equal("https://example.com/page", (await Reader(new FakeAddressBar("example.com/page")).ReadAsync(Edge, CancellationToken.None)).Url);

    [Fact]
    public async Task OffSwitchSkipsAddress()
    {
        var bar = new FakeAddressBar("https://example.com");
        var context = await new ContextReader(bar, () => false, TimeSpan.FromSeconds(1)).ReadAsync(Edge, CancellationToken.None);
        Assert.Equal(0, bar.Calls);
        Assert.Null(context.Url);
    }

    [Fact]
    public async Task OneReadAtATime()
    {
        var bar = new FakeAddressBar("https://example.com", Timeout.InfiniteTimeSpan);
        var reader = Reader(bar, TimeSpan.FromMilliseconds(50));
        await reader.ReadAsync(Edge, CancellationToken.None);
        await reader.ReadAsync(Edge, CancellationToken.None);
        Assert.Equal(1, bar.Calls);
        bar.Delay = TimeSpan.Zero;
        bar.Release();
        await bar.Finished.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(50);
        Assert.Equal("https://example.com", (await reader.ReadAsync(Edge, CancellationToken.None)).Url);
    }

    [Fact]
    public async Task BusyReadIsWaitedFor()
    {
        // A duplicate copy's read is still running when a new image arrives: the new one waits for it, then reads.
        var bar = new FakeAddressBar("https://example.com", TimeSpan.FromMilliseconds(150));
        var reader = Reader(bar, TimeSpan.FromSeconds(2));
        using var cancel = new CancellationTokenSource();
        var abandoned = reader.ReadAsync(Edge, cancel.Token);
        cancel.Cancel();
        await abandoned;
        Assert.Equal("https://example.com", (await reader.ReadAsync(Edge, CancellationToken.None)).Url);
        Assert.Equal(2, bar.Calls);
    }

    [Fact]
    public void UiaReadsNothingFromAWindowlessHandle() => Assert.Null(new UiaAddressBar().Read(0));

    [Fact] public void OsascriptRunnerReturnsOutput() => Assert.Skip("mac only: osascript");
    [Fact] public void OsascriptRunnerKillsAtTimeout() => Assert.Skip("mac only: osascript");

    static ContextReader Reader(IAddressBar bar, TimeSpan? timeout = null) =>
        new(bar, () => true, timeout ?? TimeSpan.FromSeconds(2));

    /// <summary>Answers after a delay; an infinite delay blocks until <see cref="Release"/>.</summary>
    sealed class FakeAddressBar(string? reply, TimeSpan? delay = null) : IAddressBar
    {
        readonly ManualResetEventSlim gate = new(false);
        int calls;
        public int Calls => calls;
        public nint LastWindow { get; private set; }
        public TimeSpan Delay { get; set; } = delay ?? TimeSpan.Zero;
        public TaskCompletionSource Finished { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string? Read(nint window)
        {
            Interlocked.Increment(ref calls);
            LastWindow = window;
            if (Delay == Timeout.InfiniteTimeSpan) gate.Wait();
            else if (Delay > TimeSpan.Zero) gate.Wait(Delay);
            Finished.TrySetResult();
            return reply;
        }

        public void Release() => gate.Set();
    }
}

/// <summary>Against a real browser: set CAPTURE_LIVE_BROWSER to a process name with a page open (e.g. msedge).</summary>
public class LiveBrowserAddressTests
{
    [Fact]
    public void ReadsTheOpenPage()
    {
        if (Environment.GetEnvironmentVariable("CAPTURE_LIVE_BROWSER") is not { Length: > 0 } name)
        {
            Assert.Skip("live only: set CAPTURE_LIVE_BROWSER");
            return;
        }
        var windows = System.Diagnostics.Process.GetProcessesByName(name).Select(p => p.MainWindowHandle).Where(h => h != 0).ToList();
        Assert.NotEmpty(windows);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var urls = windows.Select(h => Capture.Core.Inputs.BrowserAddress.WebUrl(new UiaAddressBar().Read(h))).ToList();
        TestContext.Current.TestOutputHelper?.WriteLine($"{windows.Count} window(s), {clock.ElapsedMilliseconds} ms: {string.Join(", ", urls)}");
        Assert.Contains(urls, u => u is not null && u.Contains("example.com"));
    }
}
