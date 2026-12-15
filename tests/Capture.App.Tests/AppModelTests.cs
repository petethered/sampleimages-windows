using Capture.App;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Auth;
using Capture.Core.Inputs;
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

    public static async Task<AppHarness> CreateAsync(FakeApi? api = null, string? token = null)
    {
        var h = new AppHarness(api ?? new FakeApi(), token);
        h.Store = await LocalStore.OpenAsync(Path.Combine(h.Root, "store"));
        h.Queue = new UploadQueue(h.Store, h.Api, h.Time, (_, _) => Task.CompletedTask);
        h.Engine = new CaptureEngine(h.Settings, h.Store, h.Queue, h.Api, new FakeNormalizer(), new FakeAnalyzer(), new FixedContext(null),
            new FakeWriter(), h.Time);
        h.Engine.HudRequested += m => { lock (h.Hud) h.Hud.Add(m); };
        h.Model = new AppModel(h.Settings, h.Tokens, h.Api, h.Store, h.Queue, h.Engine, h.Clipboard, h.Folder, new FixedContext(null));
        return h;
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);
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
        Assert.True(await Eventually(() => h.Store.Records.Count == 1));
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
        Assert.True(await Eventually(() => h.Store.Records.Count == 1));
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
        Assert.True(await Eventually(() => h.Store.Records.Count == 1));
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

    static async Task<bool> Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        return condition();
    }
}
