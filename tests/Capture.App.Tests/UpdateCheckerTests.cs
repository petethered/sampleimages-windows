using Capture.App.ViewModels;
using Capture.Core;
using Capture.Core.Updates;

namespace Capture.App.Tests;

public sealed class FakeUpdates : IUpdateSource
{
    public bool Installed { get; init; } = true;
    public string CurrentVersion { get; init; } = "1.0.0";
    public string? Newer { get; set; }
    public bool Fail { get; set; }
    public int Checks;
    public int Installs;
    /// <summary>When set, checks and installs wait for it.</summary>
    public TaskCompletionSource? Gate { get; set; }

    public Task<string?> NewerVersionAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Checks);
        if (Gate is { } gate) return gate.Task.ContinueWith(_ => Fail ? throw new HttpRequestException("offline") : Newer);
        return Fail ? Task.FromException<string?>(new HttpRequestException("offline")) : Task.FromResult(Newer);
    }

    public Task DownloadAndRestartAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref Installs);
        if (Gate is { } gate) return gate.Task;
        return Fail ? Task.FromException(new HttpRequestException("offline")) : Task.CompletedTask;
    }
}

public class UpdateCheckerTests
{
    [Fact]
    public async Task DailyCheckSetsAvailableVersion()
    {
        var updates = new FakeUpdates { Newer = "1.0.1" };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        h.Model.Start();
        h.Time.Advance(UpdateChecker.FirstCheckDelay);
        Assert.True(await AppHarness.Eventually(() => h.Model.Updates.AvailableVersion == "1.0.1"));
        Assert.NotNull(h.Settings.LastUpdateCheck);
        // Not again within the day, even though the timer keeps ticking.
        h.Time.Advance(TimeSpan.FromHours(12));
        await Task.Delay(50);
        Assert.Equal(1, updates.Checks);
        h.Time.Advance(TimeSpan.FromHours(13));
        Assert.True(await AppHarness.Eventually(() => updates.Checks == 2));
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task NoCheckWhenSettingOff()
    {
        var updates = new FakeUpdates { Newer = "1.0.1" };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        h.Model.Updates.AutomaticallyChecks = false;
        Assert.False(h.Settings.CheckUpdates);
        h.Model.Start();
        h.Time.Advance(TimeSpan.FromDays(2));
        await Task.Delay(50);
        Assert.Equal(0, updates.Checks);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task NotInstalledSkipsChecks()
    {
        var updates = new FakeUpdates { Installed = false, Newer = "1.0.1" };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        h.Model.Start();
        h.Time.Advance(TimeSpan.FromDays(2));
        await h.Model.Updates.CheckNowAsync();
        Assert.Equal(0, updates.Checks);
        Assert.Null(h.Model.Updates.AvailableVersion);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task CheckNowSaysUpToDate()
    {
        using var h = await AppHarness.CreateAsync(token: "tok", updates: new FakeUpdates());
        await h.Model.Updates.CheckNowAsync();
        Assert.Equal(HudMessages.UpToDate, h.Hud.LastOrDefault());
    }

    [Fact]
    public async Task CheckNowFindingOneSaysWhereToInstall()
    {
        using var h = await AppHarness.CreateAsync(token: "tok", updates: new FakeUpdates { Newer = "1.0.1" });
        await h.Model.Updates.CheckNowAsync();
        Assert.Equal("1.0.1", h.Model.Updates.AvailableVersion);
        Assert.Equal("SampleImages 1.0.1 is available. Click the tray icon to install it.", h.Hud.LastOrDefault());
    }

    [Fact]
    public async Task CheckNowDuringAScheduledCheckWaitsForIt()
    {
        var updates = new FakeUpdates { Gate = new TaskCompletionSource() };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        h.Model.Start();
        h.Time.Advance(UpdateChecker.FirstCheckDelay);
        Assert.True(await AppHarness.Eventually(() => updates.Checks == 1));
        var now = h.Model.Updates.CheckNowAsync();
        Assert.False(now.IsCompleted);
        updates.Gate.SetResult();
        await now;
        Assert.Equal(1, updates.Checks);
        Assert.Equal(HudMessages.UpToDate, h.Hud.LastOrDefault());
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task InstallSaysItsDownloadingAndRunsOnce()
    {
        var updates = new FakeUpdates { Newer = "1.0.1" };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        await h.Model.Updates.CheckNowAsync();
        updates.Gate = new TaskCompletionSource();
        var first = h.Model.Updates.InstallAsync();
        var second = h.Model.Updates.InstallAsync();
        Assert.Equal(HudMessages.Downloading, h.Hud.LastOrDefault());
        updates.Gate.SetResult();
        await Task.WhenAll(first, second);
        Assert.Equal(1, updates.Installs);
    }

    [Fact]
    public async Task CheckNowFailureSaysTryLater()
    {
        using var h = await AppHarness.CreateAsync(token: "tok", updates: new FakeUpdates { Fail = true });
        await h.Model.Updates.CheckNowAsync();
        Assert.Equal(HudMessages.UpdateCheckFailed, h.Hud.LastOrDefault());
    }

    [Fact]
    public async Task ScheduledFailureIsQuiet()
    {
        var updates = new FakeUpdates { Fail = true };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        h.Model.Start();
        h.Time.Advance(UpdateChecker.FirstCheckDelay);
        Assert.True(await AppHarness.Eventually(() => updates.Checks == 1));
        await Task.Delay(50);
        Assert.Empty(h.Hud);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task InstallFailureSaysTryLater()
    {
        var updates = new FakeUpdates { Newer = "1.0.1" };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        await h.Model.Updates.CheckNowAsync();
        updates.Fail = true;
        await h.Model.Updates.InstallAsync();
        Assert.Equal(1, updates.Installs);
        Assert.Equal(HudMessages.UpdateInstallFailed, h.Hud.LastOrDefault());
    }

    [Fact]
    public async Task FlyoutShowsUpdateNoticeWithInstall()
    {
        var updates = new FakeUpdates { Newer = "1.0.1" };
        using var h = await AppHarness.CreateAsync(token: "tok", updates: updates);
        var vm = new FlyoutViewModel(h.Model, h.Queue, h.Time, () => { }, () => { }, _ => { });
        Assert.Null(vm.Notice);
        await h.Model.Updates.CheckNowAsync();
        Assert.Equal("SampleImages 1.0.1 is available.", vm.Notice?.Text);
        Assert.Equal("Install…", vm.Notice?.ActionLabel);
        vm.Notice!.Action!();
        Assert.True(await AppHarness.Eventually(() => updates.Installs == 1));
    }

    [Fact]
    public async Task UpdateNoticeOutranksTheShortcutNotice()
    {
        using var h = await AppHarness.CreateAsync(token: "tok", updates: new FakeUpdates { Newer = "1.0.1" });
        var vm = new FlyoutViewModel(h.Model, h.Queue, h.Time, () => { }, () => { }, _ => { });
        h.Model.HotkeyNotice = "Ctrl+Shift+4 is taken by another app. Choose another shortcut in Settings.";
        await h.Model.Updates.CheckNowAsync();
        Assert.Equal("SampleImages 1.0.1 is available.", vm.Notice?.Text);
    }

    [Fact]
    public async Task SignInNoticeOutranksTheUpdate()
    {
        using var h = await AppHarness.CreateAsync(updates: new FakeUpdates { Newer = "1.0.1" });
        var vm = new FlyoutViewModel(h.Model, h.Queue, h.Time, () => { }, () => { }, _ => { });
        await h.Model.Updates.CheckNowAsync();
        Assert.Equal("Sign in to upload: captures are queued.", vm.Notice?.Text);
    }

    [Fact]
    public async Task SettingsShowUpdateRowInstalled()
    {
        using var h = await AppHarness.CreateAsync(token: "tok", updates: new FakeUpdates { CurrentVersion = "1.2.3" });
        var vm = new SettingsViewModel(h.Model, new FakeLoginItem(), "C:\\x", _ => { });
        Assert.Equal("You're on SampleImages 1.2.3.", vm.UpdateHint);
        Assert.True(vm.CanCheckForUpdates);
        Assert.True(vm.CheckUpdates);
        vm.CheckUpdates = false;
        Assert.False(h.Settings.CheckUpdates);
    }

    [Fact]
    public async Task SettingsShowUpdateRowNotInstalled()
    {
        using var h = await AppHarness.CreateAsync(token: "tok", updates: new FakeUpdates { Installed = false, CurrentVersion = "1.2.3" });
        var vm = new SettingsViewModel(h.Model, new FakeLoginItem(), "C:\\x", _ => { });
        Assert.Equal("You're on SampleImages 1.2.3. Updates work in the installed app.", vm.UpdateHint);
        Assert.False(vm.CanCheckForUpdates);
        Assert.False(vm.CheckUpdates);
    }
}
