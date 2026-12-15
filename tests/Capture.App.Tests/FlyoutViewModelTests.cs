using Capture.App.ViewModels;
using Capture.Core.Api;
using Capture.Core.Store;
using Capture.Core.Tests;

namespace Capture.App.Tests;

public class FlyoutViewModelTests
{
    static async Task<(AppHarness, FlyoutViewModel, List<string>)> Create(string? token = "t", params CaptureRecord[] records)
    {
        var h = await AppHarness.CreateAsync(token: token);
        foreach (var r in records) await h.Store.AddAsync(r, [], []);
        var opened = new List<string>();
        var vm = new FlyoutViewModel(h.Model, h.Queue, h.Time, openSettings: () => opened.Add("settings"), quit: () => opened.Add("quit"),
            openUrl: url => opened.Add(url));
        return (h, vm, opened);
    }

    static CaptureRecord At(int seconds, CaptureStatus? status = null, string? app = "Terminal", string ocr = "") =>
        Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(1_797_000_000 - seconds), status: status ?? CaptureStatus.Uploaded, app: app, ocr: ocr);

    [Fact]
    public async Task NoticeOrder()
    {
        var (h, vm, opened) = await Create(token: null, At(10, new CaptureStatus.Held("Verify your email to upload")));
        using var _ = h;
        Assert.Equal("Sign in to upload: captures are queued.", vm.Notice?.Text);
        Assert.Equal("Sign in…", vm.Notice?.ActionLabel);
        vm.Notice!.Action!();
        Assert.Equal(["settings"], opened);

        await h.Model.SignInAsync("a@b.c", "pw", "PC");
        vm.Refresh();
        Assert.Equal("Verify your email to upload. The link in your inbox finishes it.", vm.Notice?.Text);
        Assert.Null(vm.Notice?.ActionLabel);
    }

    [Fact]
    public async Task NoNoticeWhenAllIsWell()
    {
        var (h, vm, _) = await Create("t", At(10));
        using var _h = h;
        Assert.Null(vm.Notice);
    }

    [Fact]
    public async Task EmptyTexts()
    {
        var (h, vm, _) = await Create();
        using var _h = h;
        Assert.Equal("Nothing captured yet. Take a screenshot or copy an image.", vm.EmptyText);
        await h.Store.AddAsync(At(5, ocr: "hello"), [], []);
        vm.Refresh();
        Assert.Null(vm.EmptyText);
        vm.Query = "nothing-like-this";
        Assert.Equal("No captures match.", vm.EmptyText);
    }

    [Fact]
    public async Task LatestHiddenWhileSearching()
    {
        var (h, vm, _) = await Create("t", At(5, ocr: "gateway"), At(10, ocr: "gateway"), At(20, ocr: "other"));
        using var _h = h;
        Assert.NotNull(vm.Latest);
        Assert.Equal(2, vm.Rows.Count);
        Assert.True(vm.ShowEarlierLabel);
        vm.Query = "gateway";
        Assert.Null(vm.Latest);
        Assert.Equal(2, vm.Rows.Count);
        Assert.False(vm.ShowEarlierLabel);
        vm.Query = "";
        Assert.NotNull(vm.Latest);
    }

    [Fact]
    public async Task NewestTwentyWithoutSearch()
    {
        var (h, vm, _) = await Create("t", [.. Enumerable.Range(0, 30).Select(i => At(i * 10))]);
        using var _h = h;
        Assert.Equal(19, vm.Rows.Count);
        Assert.Equal(h.Store.Records[0].Id, vm.Latest?.Id);
    }

    [Fact]
    public async Task LinksDisabledUntilUploaded()
    {
        var (h, vm, _) = await Create("t", At(5, CaptureStatus.Queued), At(10, CaptureStatus.Uploaded));
        using var _h = h;
        Assert.False(vm.Latest!.LinksEnabled);
        Assert.True(vm.Rows[0].LinksEnabled);
    }

    [Fact]
    public async Task StatusTexts()
    {
        var (h, vm, _) = await Create("t");
        using var _h = h;
        CaptureItemViewModel Item(CaptureStatus s, bool signedIn = true) => new(At(1, s), signedIn, h.Engine, h.Queue, h.Time);
        Assert.Equal("Uploading", Item(CaptureStatus.Queued).StatusText);
        Assert.Equal("Waiting for sign-in", Item(CaptureStatus.Queued, signedIn: false).StatusText);
        Assert.Equal("Uploading", Item(CaptureStatus.Uploading).StatusText);
        Assert.Equal("Uploaded", Item(CaptureStatus.Uploaded).StatusText);
        var failed = Item(new CaptureStatus.Failed("Too large to upload (25 MB limit)."));
        Assert.Equal("Failed", failed.StatusText);
        Assert.Equal("Too large to upload (25 MB limit).", failed.FailureText);
        Assert.True(failed.CanRetry);
        Assert.Equal("Too large to upload (25 MB limit).", failed.RowStatus);
        Assert.Equal(StatusTone.Problem, failed.RowTone);
        Assert.Equal("Uploaded", Item(CaptureStatus.Uploaded).RowStatus);
        Assert.Equal(StatusTone.Ok, Item(CaptureStatus.Uploaded).RowTone);
        var held = Item(new CaptureStatus.Held("Verify your email to upload"));
        Assert.Equal("Waiting", held.StatusText);
        Assert.Equal("Verify your email to upload", held.FailureText);
        Assert.False(held.CanRetry);
    }

    [Fact]
    public async Task AppLineWindowAndOtherDevice()
    {
        var (h, _, _) = await Create("t");
        using var _h = h;
        var remote = Fixtures.Record(app: "Safari", window: "Docs", source: CaptureSource.Remote, status: CaptureStatus.Uploaded);
        var item = new CaptureItemViewModel(remote, true, h.Engine, h.Queue, h.Time);
        Assert.Equal("Safari · other device", item.AppLine);
        Assert.Equal("“Docs”", item.WindowLine);
        Assert.Equal("Screenshot", new CaptureItemViewModel(Fixtures.Record(app: null), true, h.Engine, h.Queue, h.Time).AppLine);
        Assert.Equal("Clipboard", new CaptureItemViewModel(Fixtures.Record(app: "  ", kind: CaptureKind.Clipboard), true, h.Engine, h.Queue, h.Time).AppLine);
        Assert.Null(new CaptureItemViewModel(Fixtures.Record(window: ""), true, h.Engine, h.Queue, h.Time).WindowLine);
    }

    [Theory]
    [InlineData(20, "now")]
    [InlineData(120, "2 min. ago")]
    [InlineData(3 * 3600, "3 hr. ago")]
    [InlineData(30 * 3600, "yesterday")]
    [InlineData(4 * 86400, "4 days ago")]
    public void RelativeTimes(int secondsAgo, string expected)
    {
        var now = new DateTimeOffset(2026, 12, 14, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal(expected, CaptureItemViewModel.Relative(now.AddSeconds(-secondsAgo), now, TimeZoneInfo.Utc));
    }

    [Fact]
    public void OldCapturesShowTheDate()
    {
        var now = new DateTimeOffset(2026, 12, 14, 18, 0, 0, TimeSpan.Zero);
        Assert.Equal("Nov 2", CaptureItemViewModel.Relative(new DateTimeOffset(2026, 11, 2, 9, 0, 0, TimeSpan.Zero), now, TimeZoneInfo.Utc));
    }

    [Fact]
    public async Task FooterCommands()
    {
        var (h, vm, opened) = await Create("t");
        using var _h = h;
        Assert.Equal("Pause capture", vm.PauseLabel);
        vm.TogglePauseCommand.Execute(null);
        Assert.True(h.Model.Paused);
        Assert.Equal("Resume capture", vm.PauseLabel);
        vm.OpenWebAppCommand.Execute(null);
        vm.OpenSettingsCommand.Execute(null);
        vm.QuitCommand.Execute(null);
        Assert.Equal(["https://capture.sampleimages.com/", "settings", "quit"], opened);
    }

    [Fact]
    public async Task CopyAiPasteFlipsToCopiedThenBack()
    {
        var (h, vm, _) = await Create("t");
        using var _h = h;
        var r = Fixtures.Record(status: CaptureStatus.Uploaded, remote: Samples.Remote()) with { RemoteFetchedAt = h.Time.GetUtcNow() };
        await h.Store.AddAsync(r, [], []);
        vm.Refresh();
        await vm.Latest!.CopyAiPasteCommand.ExecuteAsync(null);
        Assert.True(vm.Latest.CopiedAi);
        Assert.Equal("Copied", vm.Latest.AiLabel);
        h.Time.Advance(TimeSpan.FromSeconds(1.3));
        Assert.True(await Eventually(() => !vm.Latest.CopiedAi));
        Assert.Equal("Copy for AI paste", vm.Latest.AiLabel);
    }

    static async Task<bool> Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(10);
        return condition();
    }
}
