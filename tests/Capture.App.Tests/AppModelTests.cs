using Capture.App;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Auth;
using Capture.Core.Inputs;
using Capture.Core.Realtime;
using Capture.Core.Settings;
using Capture.Core.Store;
using Capture.Core.Tests;
using Microsoft.Extensions.Time.Testing;

namespace Capture.App.Tests;

public sealed class MemoryTokenStore(string? token = null) : ITokenStore
{
    public string? Token { get; private set; } = token;
    public bool FailSaves { get; set; }
    public string? Read() => Token;
    public void Save(string token)
    {
        if (FailSaves) throw new System.ComponentModel.Win32Exception(5);
        Token = token;
    }
    public void Delete() => Token = null;
}

public sealed class FakeClipboardSource : IClipboardSource
{
    public event Action<CopiedImage>? ImageCopied;
    public bool Paused { get; set; }
    public void Copy(CopiedImage image) { if (!Paused) ImageCopied?.Invoke(image); }
}

public sealed class FakeFolder : IScreenshotFolder
{
    public event Action<string>? FileAppeared;
    public string? Path => @"C:\Users\test\Pictures\Screenshots";
    public bool Watching { get; private set; }
    public FolderWatchMode? Mode { get; private set; }
    public void Apply(FolderWatchMode mode) { Mode = mode; Watching = mode != FolderWatchMode.Off; }
    public void Appear(string path) => FileAppeared?.Invoke(path);
}

/// <summary>An AppModel over fakes, with a real store, queue and engine.</summary>
public sealed class AppHarness : IDisposable
{
    public readonly string Root = Fixtures.TempDir();
    public readonly FakeTimeProvider Time = new(DateTimeOffset.FromUnixTimeSeconds(1_797_000_000));
    public readonly FakeApi Api;
    public readonly MemoryTokenStore Tokens;
    public readonly FakeClipboardSource Clipboard = new();
    public readonly FakeFolder Folder = new();
    public readonly AppSettings Settings;
    public readonly List<string> Hud = [];
    public LocalStore Store = null!;
    public UploadQueue Queue = null!;
    public CaptureEngine Engine = null!;
    public AppModel Model = null!;

    AppHarness(FakeApi api, string? token)
    {
        Api = api;
        Tokens = new MemoryTokenStore(token);
        Settings = AppSettings.Load(Path.Combine(Root, "settings.json"));
    }

    public static async Task<AppHarness> CreateAsync(FakeApi? api = null, string? token = null, ISseTransport? transport = null,
        FakeHotkey? hotkey = null, FakeSnipLauncher? snips = null, IContextReader? context = null, Capture.Core.Updates.IUpdateSource? updates = null)
    {
        var h = new AppHarness(api ?? new FakeApi(), token);
        h.Store = await LocalStore.OpenAsync(Path.Combine(h.Root, "store"));
        h.Queue = new UploadQueue(h.Store, h.Api, h.Time, (_, _) => Task.CompletedTask);
        h.Engine = new CaptureEngine(h.Settings, h.Store, h.Queue, h.Api, new FakeNormalizer(), new FakeAnalyzer(), new FixedContext(null),
            new FakeWriter(), h.Time);
        h.Engine.HudRequested += m => { lock (h.Hud) h.Hud.Add(m); };
        // Backoff waits forever (until cancelled), so a test sees one connection at a time.
        var realtime = transport is null ? null : new RealtimeClient(h.Api, transport, h.Time, (_, ct) => Task.Delay(Timeout.Infinite, ct));
        h.Model = new AppModel(TestServices.Build(h, context: context, realtime: realtime, hotkey: hotkey, snips: snips, updates: updates), a => a());
        return h;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    /// <summary>Waits up to 2 s for <paramref name="condition"/>; returns whether it came true.</summary>
    public static async Task<bool> Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        return condition();
    }
}

public class AppModelTests
{
    [Theory]
    [InlineData(ApiErrorKind.InvalidLogin, "That email and password don't match an account.")]
    [InlineData(ApiErrorKind.RateLimited, "Too many sign-in attempts. Wait 15 minutes and try again.")]
    [InlineData(ApiErrorKind.Network, "Can't reach api.sampleimages.com. Check your connection.")]
    [InlineData(ApiErrorKind.Server, "Sign-in failed. Try again in a minute.")]
    [InlineData(ApiErrorKind.Rejected, "Sign-in failed. Try again in a minute.")]
    public void SignInMessage(ApiErrorKind kind, string expected) =>
        Assert.Equal(expected, AppModel.SignInMessage(new ApiException(kind)));

    [Fact]
    public async Task SignInSavesTokenAndResumesQueue()
    {
        using var h = await AppHarness.CreateAsync(new FakeApi { SignIn = () => new SignInResult("dev-token", false), Me = () => new Account("a@b.c", false) });
        Assert.False(h.Model.SignedIn);
        Assert.True(await h.Model.SignInAsync("  a@b.c ", "pw", "Windows · PC"));
        Assert.Equal("dev-token", h.Tokens.Token);
        Assert.True(h.Model.SignedIn);
        Assert.True(h.Engine.SignedIn);
        Assert.False(h.Queue.SignedOut);
        Assert.Equal(new Account("a@b.c", false), h.Model.Account);
        Assert.Null(h.Model.SignInError);
        Assert.False(h.Model.SignInBusy);
    }

    [Fact]
    public async Task SignInTrimsEmailAndUsesMeAfterwards()
    {
        using var h = await AppHarness.CreateAsync(new FakeApi { Me = () => new Account("Real@B.C", true) });
        await h.Model.SignInAsync(" a@b.c ", "pw", "PC");
        Assert.Equal(new Account("Real@B.C", true), h.Model.Account);
    }

    [Fact]
    public async Task SignInFailureSaysWhy()
    {
        using var h = await AppHarness.CreateAsync(new FakeApi { SignIn = () => throw new ApiException(ApiErrorKind.InvalidLogin, 401) });
        Assert.False(await h.Model.SignInAsync("a@b.c", "bad", "PC"));
        Assert.Equal("That email and password don't match an account.", h.Model.SignInError);
        Assert.Null(h.Tokens.Token);
        Assert.False(h.Model.SignedIn);
    }

    [Fact]
    public async Task TokenSaveFailureSays()
    {
        using var h = await AppHarness.CreateAsync();
        h.Tokens.FailSaves = true;
        Assert.False(await h.Model.SignInAsync("a@b.c", "pw", "PC"));
        Assert.Equal("Couldn't save the sign-in to Credential Manager.", h.Model.SignInError);
        Assert.False(h.Model.SignedIn);
    }

    [Fact]
    public async Task LaunchOfflineKeepsSignedInOffline()
    {
        using var h = await AppHarness.CreateAsync(new FakeApi { Me = () => throw new ApiException(ApiErrorKind.Network) }, token: "t");
        await h.Model.LoadAccountAsync();
        Assert.Equal(new Account("", true), h.Model.Account);
        Assert.True(h.Model.SignedIn);
    }

    [Fact]
    public async Task LaunchWithARevokedTokenSignsOut()
    {
        using var h = await AppHarness.CreateAsync(new FakeApi { Me = () => throw new ApiException(ApiErrorKind.Unauthorized, 401) }, token: "t");
        await h.Model.LoadAccountAsync();
        Assert.Null(h.Model.Account);
        Assert.Null(h.Tokens.Token);
        Assert.False(h.Model.SignedIn);
    }

    async Task<AppHarness> SignedOutByQueue(Func<Account> me)
    {
        var h = await AppHarness.CreateAsync(new FakeApi(FakeApi.FailUpload(ApiErrorKind.Unauthorized, 401)) { Me = me }, token: "t");
        await h.Store.AddAsync(Fixtures.Record(), "x"u8.ToArray(), []);
        await h.Queue.DrainAsync(_ => Task.CompletedTask);
        Assert.True(h.Queue.SignedOut);
        return h;
    }

    [Fact]
    public async Task RevokedTokenSignsOutAfterMeConfirms()
    {
        using var h = await SignedOutByQueue(() => throw new ApiException(ApiErrorKind.Unauthorized, 401));
        await h.Model.SignOutIfTokenRevokedAsync();
        Assert.Null(h.Tokens.Token);
        Assert.False(h.Model.SignedIn);
        Assert.Equal(HudMessages.SignedOut, h.Hud.LastOrDefault());
        Assert.Equal(CaptureStatus.Queued, h.Store.Records[0].Status);
    }

    [Fact]
    public async Task MeSucceedsAfter401KeepsToken()
    {
        using var h = await SignedOutByQueue(() => new Account("a@b.c", true));
        await h.Model.SignOutIfTokenRevokedAsync();
        Assert.Equal("t", h.Tokens.Token);
        Assert.False(h.Queue.SignedOut);
    }

    [Fact]
    public async Task SignOutKeepsCapturesAndMakesNoApiCall()
    {
        using var h = await AppHarness.CreateAsync(token: "t");
        await h.Store.AddAsync(Fixtures.Record(), [], []);
        h.Model.SignOut();
        Assert.Null(h.Tokens.Token);
        Assert.False(h.Model.SignedIn);
        Assert.False(h.Engine.SignedIn);
        Assert.Single(h.Store.Records);
        Assert.Empty(h.Api.Fetched);
    }

    [Fact]
    public async Task ClipboardImagesAreIngested()
    {
        using var h = await AppHarness.CreateAsync(token: "t");
        h.Model.Start();
        h.Clipboard.Copy(new CopiedImage(FixtureImages.Image("c1"), new FrontApp("msedge", "Microsoft Edge", "Docs"), MarkedScreenshot: true));
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        Assert.Equal(CaptureSource.Clipboard, h.Store.Records[0].Source);
        Assert.Equal(CaptureKind.Screenshot, h.Store.Records[0].Kind);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task FolderFilesAreIngestedWithTheirName()
    {
        using var h = await AppHarness.CreateAsync(token: "t");
        var file = Path.Combine(h.Root, "Screenshot (9).png");
        File.WriteAllBytes(file, FixtureImages.Image("f1"));
        h.Model.Start();
        Assert.Equal(FolderWatchMode.Auto, h.Folder.Mode);
        h.Folder.Appear(file);
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        Assert.Equal("Screenshot (9).png", h.Store.Records[0].Meta.Filename);
        Assert.True(File.Exists(file));
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task PausedStopsClipboardAndFolder()
    {
        using var h = await AppHarness.CreateAsync(token: "t");
        h.Model.Start();
        h.Model.Paused = true;
        Assert.True(h.Settings.Paused);
        Assert.True(h.Clipboard.Paused);
        var file = Path.Combine(h.Root, "Screenshot (10).png");
        File.WriteAllBytes(file, FixtureImages.Image("f2"));
        h.Folder.Appear(file);
        h.Clipboard.Copy(new CopiedImage(FixtureImages.Image("c2"), null, false));
        await Task.Delay(200);
        Assert.Empty(h.Store.Records);
        h.Model.Paused = false;
        Assert.False(h.Clipboard.Paused);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task ResumeKicksQueueAndRefreshesAStaleAccount()
    {
        var calls = 0;
        using var h = await AppHarness.CreateAsync(new FakeApi { Me = () => { calls++; return new Account("a@b.c", calls > 1); } }, token: "t");
        await h.Model.LoadAccountAsync();
        Assert.False(h.Model.Account!.EmailVerified);
        await h.Model.OnResumeAsync();
        Assert.True(h.Model.Account!.EmailVerified);
        await h.Model.OnResumeAsync();
        Assert.Equal(2, calls);   // verified now: not stale any more
    }

    /// <summary>A UI thread that is busy (blocked in OnExit): nothing posted to it ever runs.</summary>
    sealed class StuckContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state) { }
        public override void Send(SendOrPostCallback d, object? state) { }
    }

    [Fact]
    public async Task StopDoesNotNeedTheUiThread()
    {
        using var h = await AppHarness.CreateAsync(token: "t");
        var stopped = await Task.Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(new StuckContext());
            h.Model.Start();
            Thread.Sleep(100);
            return h.Model.StopAsync().Wait(TimeSpan.FromSeconds(2));
        });
        Assert.True(stopped);
    }

    [Fact]
    public async Task ClipboardCapturesDoNotRunOnTheUiThread()
    {
        using var h = await AppHarness.CreateAsync(token: "t");
        var ui = new StuckContext();
        await Task.Run(() =>
        {
            SynchronizationContext.SetSynchronizationContext(ui);
            h.Model.Start();
            h.Clipboard.Copy(new CopiedImage(FixtureImages.Image("bg"), null, false));
        });
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        await h.Model.StopAsync();
    }

    public static TheoryData<bool, bool, CaptureStatus[], TrayState> TrayCases => new()
    {
        { true, true, [CaptureStatus.Queued], TrayState.Paused },
        { false, false, [], TrayState.Warning },
        { false, true, [new CaptureStatus.Failed("x")], TrayState.Warning },
        { false, true, [new CaptureStatus.Held("x"), CaptureStatus.Queued], TrayState.Warning },
        { false, true, [CaptureStatus.Uploaded, CaptureStatus.Uploading], TrayState.Uploading },
        { false, true, [CaptureStatus.Queued], TrayState.Uploading },
        { false, true, [CaptureStatus.Uploaded], TrayState.Idle },
        { false, true, [], TrayState.Idle },
    };

    [Theory]
    [MemberData(nameof(TrayCases))]
    public void ComputeTrayState(bool paused, bool signedIn, CaptureStatus[] statuses, TrayState expected) =>
        Assert.Equal(expected, AppModel.ComputeTrayState(paused, signedIn, [.. statuses.Select(s => Fixtures.Record(status: s))]));

}

/// <summary>Opens a stream that sends one keepalive, then stays open until cancelled.</summary>
public sealed class HangingTransport : ISseTransport
{
    int opens;
    public int Opens => Volatile.Read(ref opens);
    public TaskCompletionSource Closed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IAsyncEnumerable<string>> OpenAsync(Uri url, CancellationToken ct)
    {
        Interlocked.Increment(ref opens);
        return Task.FromResult(Lines(ct));
    }

    async IAsyncEnumerable<string> Lines([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        yield return ":keepalive";
        try { await Task.Delay(Timeout.Infinite, ct); }
        finally { Closed.TrySetResult(); }
    }
}

public class AppModelRealtimeTests
{
    static FakeApi Api() => new() { Token = () => new RealtimeToken("t", 0, 3_600_000, "capture:abc", "main.realtime.ably.net") };

    static async Task Eventually(Func<bool> condition) => Assert.True(await AppHarness.Eventually(condition));

    [Fact]
    public async Task RealtimeStartsWhenSignedIn()
    {
        var transport = new HangingTransport();
        using var h = await AppHarness.CreateAsync(Api(), token: "dev", transport: transport);
        h.Model.Start();
        await Eventually(() => h.Model.Live);
        Assert.Equal(1, transport.Opens);
        await h.Model.StopAsync();
        Assert.False(h.Model.Live);
    }

    [Fact]
    public async Task ConnectingCatchesUp()
    {
        var api = Api();
        var c = Samples.Remote("AAAAAAAAAAAAAAAA");
        api.Recent = [c];
        api.Downloads[c.PrivateUrl] = FixtureImages.Image("elsewhere");
        using var h = await AppHarness.CreateAsync(api, token: "dev", transport: new HangingTransport());
        h.Model.Start();
        await Eventually(() => h.Store.Records.Any(r => r.Remote?.PublicId == c.PublicId));
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task NoRealtimeUntilSignIn()
    {
        var transport = new HangingTransport();
        using var h = await AppHarness.CreateAsync(Api(), token: null, transport: transport);
        h.Model.Start();
        await Task.Delay(100);
        Assert.Equal(0, transport.Opens);
        Assert.True(await h.Model.SignInAsync("a@b.c", "pw", "PC"));
        await Eventually(() => h.Model.Live);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task SignOutStopsRealtime()
    {
        var transport = new HangingTransport();
        using var h = await AppHarness.CreateAsync(Api(), token: "dev", transport: transport);
        h.Model.Start();
        await Eventually(() => h.Model.Live);
        h.Model.SignOut();
        await transport.Closed.Task.WaitAsync(TimeSpan.FromSeconds(2));
        await Eventually(() => !h.Model.Live);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task NoRealtimeLeavesLiveOff()
    {
        // A model built without a realtime client (Background.Realtime is null) never reports live updates.
        using var h = await AppHarness.CreateAsync(Api(), token: null, transport: null);
        h.Model.Start();
        Assert.True(await h.Model.SignInAsync("a@b.c", "pw", "PC"));
        await Task.Delay(100);
        Assert.False(h.Model.Live);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task QuickSignOutAndInKeepsLive()
    {
        // The old connection ending after the new one starts mustn't switch the status off.
        var transport = new HangingTransport();
        using var h = await AppHarness.CreateAsync(Api(), token: "dev", transport: transport);
        h.Model.Start();
        await Eventually(() => h.Model.Live);
        h.Model.SignOut();
        Assert.True(await h.Model.SignInAsync("a@b.c", "pw", "PC"));
        await Eventually(() => transport.Opens == 2 && h.Model.Live);
        await Task.Delay(100);
        Assert.True(h.Model.Live);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task ARevokedTokenSignsOutWhenRealtimeStops()
    {
        // The realtime token call says 401: /me confirms it, and the app signs out.
        var api = new FakeApi { Me = () => throw new ApiException(ApiErrorKind.Unauthorized, 401) };
        using var h = await AppHarness.CreateAsync(api, token: "dev", transport: new HangingTransport());
        h.Model.Start();
        await Eventually(() => !h.Model.SignedIn);
        Assert.Null(h.Tokens.Token);
        await h.Model.StopAsync();
    }
}

public sealed class FakeHotkey : Capture.Core.Hotkey.IGlobalHotkey
{
    public event Action? Pressed;
    /// <summary>Combos another app holds.</summary>
    public HashSet<Capture.Core.Hotkey.KeyCombo> Taken { get; } = [];
    public Capture.Core.Hotkey.KeyCombo? Current { get; private set; }
    public bool Register(Capture.Core.Hotkey.KeyCombo combo)
    {
        Current = null;
        if (Taken.Contains(combo)) return false;
        Current = combo;
        return true;
    }
    public void Unregister() => Current = null;
    public void Press() => Pressed?.Invoke();
}

public sealed class FakeSnipLauncher : Capture.App.Platform.ISnipLauncher
{
    public bool Opens { get; set; } = true;
    public int Launches { get; private set; }
    public bool Launch() { Launches++; return Opens; }
}

public class AppModelHotkeyTests
{
    static readonly byte[] Snip = FixtureImages.Image("snip");
    static readonly byte[] Other = FixtureImages.Image("other");
    const string Taken = "Ctrl+Shift+4 is taken by another app. Choose another shortcut in Settings.";

    [Fact]
    public async Task PressOpensSnippingToolAndNextCopyIsAHotkeyCapture()
    {
        var hotkey = new FakeHotkey();
        var snips = new FakeSnipLauncher();
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: snips);
        h.Model.Start();
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, hotkey.Current);
        hotkey.Press();
        Assert.Equal(1, snips.Launches);
        h.Clipboard.Copy(new CopiedImage(Snip, null, true));
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        Assert.Equal(CaptureSource.Hotkey, h.Store.Records[0].Source);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task HotkeyWorksWhilePaused()
    {
        var hotkey = new FakeHotkey();
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher());
        h.Model.Start();
        h.Model.Paused = true;
        hotkey.Press();
        h.Clipboard.Copy(new CopiedImage(Snip, null, true));
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        h.Clipboard.Copy(new CopiedImage(Other, null, false)); // paused again: an ordinary copy isn't captured
        await Task.Delay(100);
        Assert.Single(h.Store.Records);
        Assert.True(h.Clipboard.Paused);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task TakenShortcutShowsNotice()
    {
        var hotkey = new FakeHotkey();
        hotkey.Taken.Add(Capture.Core.Hotkey.KeyCombo.Default);
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher());
        h.Model.Start();
        Assert.Equal(Taken, h.Model.HotkeyNotice);
        var opened = 0;
        var flyout = new Capture.App.ViewModels.FlyoutViewModel(h.Model, h.Queue, h.Time, () => opened++, () => { }, _ => { });
        Assert.Equal(Taken, flyout.Notice?.Text);
        Assert.Equal("Settings…", flyout.Notice?.ActionLabel);
        flyout.Notice!.Action!();
        Assert.Equal(1, opened);
        Assert.Equal(Capture.Core.Settings.SettingsTab.Shortcut, h.Settings.SettingsTab);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task LaunchFailureSaysSo()
    {
        var hotkey = new FakeHotkey();
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher { Opens = false });
        h.Model.Start();
        hotkey.Press();
        Assert.Contains(Capture.Core.HudMessages.SnippingToolFailed, h.Hud);
        h.Clipboard.Copy(new CopiedImage(Other, null, false)); // not mistaken for a snip
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        Assert.Equal(CaptureSource.Clipboard, h.Store.Records[0].Source);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task SetHotkeyKeepsOldWhenTaken()
    {
        var hotkey = new FakeHotkey();
        var wanted = new Capture.Core.Hotkey.KeyCombo(Capture.Core.Hotkey.ModifierKeys.Control | Capture.Core.Hotkey.ModifierKeys.Alt, 0x53);
        hotkey.Taken.Add(wanted);
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher());
        h.Model.Start();
        Assert.Equal("Ctrl+Alt+S is taken by another app. Choose another shortcut in Settings.", h.Model.SetHotkey(wanted));
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, h.Settings.Hotkey);
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, hotkey.Current);
        var free = wanted with { VirtualKey = 0x44 };
        Assert.Null(h.Model.SetHotkey(free));
        Assert.Equal(free, h.Settings.Hotkey);
        Assert.Equal(free, hotkey.Current);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task TurningOffUnregisters()
    {
        var hotkey = new FakeHotkey();
        hotkey.Taken.Add(Capture.Core.Hotkey.KeyCombo.Default);
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher());
        h.Model.Start();
        Assert.Null(h.Model.SetHotkey(null));
        Assert.Null(h.Settings.Hotkey);
        Assert.Null(hotkey.Current);
        Assert.Null(h.Model.HotkeyNotice); // off is not "taken"
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task RecorderSuspendsTheShortcut()
    {
        var hotkey = new FakeHotkey();
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher());
        h.Model.Start();
        h.Model.SuspendHotkey();
        Assert.Null(hotkey.Current);
        h.Model.ResumeHotkey();
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, hotkey.Current);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task CancelledSnipWhilePausedPausesAgain()
    {
        // Esc in Snipping Tool: once the minute is up, a paused app stops looking at the clipboard again.
        var hotkey = new FakeHotkey();
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher());
        h.Model.Start();
        h.Model.Paused = true;
        hotkey.Press();
        Assert.False(h.Clipboard.Paused);
        h.Time.Advance(Capture.Core.Hotkey.SnipSession.Window + TimeSpan.FromSeconds(1));
        Assert.True(h.Clipboard.Paused);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task HotkeyCaptureUsesTheAppInFrontAtThePress()
    {
        // By the time the snip lands, Snipping Tool is in front: the context is the app the user snipped.
        var hotkey = new FakeHotkey();
        var edge = new FrontApp("msedge", "Microsoft Edge", "Docs");
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher(), context: new FixedContext(edge));
        h.Model.Start();
        hotkey.Press();
        h.Clipboard.Copy(new CopiedImage(Snip, new FrontApp("SnippingTool", "Snipping Tool", null), true));
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        Assert.Equal("Microsoft Edge", h.Store.Records[0].Meta.App);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task OnlySnippingToolsCopyEndsTheSession()
    {
        // After Esc, a browser's "Copy image" is an ordinary capture, not the snip.
        var hotkey = new FakeHotkey();
        using var h = await AppHarness.CreateAsync(token: "dev", hotkey: hotkey, snips: new FakeSnipLauncher());
        h.Model.Start();
        hotkey.Press();
        h.Clipboard.Copy(new CopiedImage(Other, null, false));
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 1));
        Assert.Equal(CaptureSource.Clipboard, h.Store.Records[0].Source);
        h.Clipboard.Copy(new CopiedImage(Snip, null, true));
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Count == 2));
        Assert.Equal(CaptureSource.Hotkey, h.Store.Records.Single(r => r.Source != CaptureSource.Clipboard).Source);
        await h.Model.StopAsync();
    }
}

public class AppModelDropTests
{
    [Fact]
    public async Task DroppedImageFileUploadsAndCopiesItsLink()
    {
        using var h = await AppHarness.CreateAsync(token: "dev");
        var path = Path.Combine(h.Root, "diagram.png");
        File.WriteAllBytes(path, FixtureImages.Image("dropped"));
        h.Model.Start();
        await h.Model.IngestDropAsync([new DropEntry.File(path)]);
        Assert.True(await AppHarness.Eventually(() => h.Store.Records.Any(r => r.Status == CaptureStatus.Uploaded)));
        var r = Assert.Single(h.Store.Records);
        Assert.Equal(CaptureSource.Dropped, r.Source);
        Assert.Equal("diagram.png", r.Meta.Filename);
        Assert.True(await AppHarness.Eventually(() => h.Hud.Contains("✓ Link copied")));
        Assert.Equal(FixtureImages.Image("dropped"), File.ReadAllBytes(path));
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task DropOfNothingUsableSaysOnlyImages()
    {
        using var h = await AppHarness.CreateAsync(token: "dev");
        await h.Model.IngestDropAsync([new DropEntry.Address("hello")]);
        Assert.Contains(Capture.Core.HudMessages.OnlyImages, h.Hud);
    }
}
