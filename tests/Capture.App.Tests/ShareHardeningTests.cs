using Capture.App.Platform;
using Capture.Core.Tests;

namespace Capture.App.Tests;

/// <summary>API-CHANGES.md item 5: hardening the share target after the 1.0.1 fix.</summary>
public class PackageIdentityTests
{
    [Fact]
    public void ThisProcessHasNoPackageIdentity() => Assert.Null(PackageIdentity.Current());

    [Fact]
    public void WarnsOnlyWhenRunningWithAnIdentity()
    {
        Assert.True(PackageIdentity.WarnIfPackaged("com.meezer.capturesampleimages_1.0.2.0_neutral__1t4w42cy35w86", "the app"));
        Assert.False(PackageIdentity.WarnIfPackaged(null, "the app"));
    }
}

public class BreakawayProcessTests
{
    static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");

    [Fact]
    public void StartsAProcess()
    {
        using var folder = new TempFolder();
        var marker = Path.Combine(folder.Path, "ran.txt");
        Assert.True(BreakawayProcess.Start(Cmd, $"/c echo ok> \"{marker}\""));
        Assert.True(SpinWait.SpinUntil(() => File.Exists(marker), TimeSpan.FromSeconds(10)), "the started process ran");
    }

    [Fact]
    public void AMissingExeIsReportedNotThrown()
    {
        using var folder = new TempFolder();
        Assert.False(BreakawayProcess.Start(Path.Combine(folder.Path, "missing.exe"), ""));
    }
}

public class ShareFlowTests
{
    static readonly byte[] Png = [0x89, (byte)'P', (byte)'N', (byte)'G', 13, 10, 26, 10, 1, 2, 3];

    static FakeSharedData OneImage()
    {
        var data = new FakeSharedData();
        data.Files.Add(("shot.png", Png));
        return data;
    }

    [Fact]
    public async Task WithoutAShareNothingHappens()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var sent = false; var started = false;
        var outcome = await ShareFlow.RunAsync(null, inbox, _ => { sent = true; return Task.FromResult(true); }, () => started = true);
        Assert.Equal(ShareOutcome.NoShare, outcome);
        Assert.False(sent);
        Assert.False(started);
    }

    [Fact]
    public async Task NothingCollectedSendsNothing()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var data = new FakeSharedData();
        data.Files.Add(("notes.txt", "hi"u8.ToArray()));
        var sent = false;
        var outcome = await ShareFlow.RunAsync(data, inbox, _ => { sent = true; return Task.FromResult(true); }, () => true);
        Assert.Equal(ShareOutcome.NothingCollected, outcome);
        Assert.False(sent);
        Assert.True(data.Completed);
    }

    [Fact]
    public async Task TheRunningAppTakesItOverThePipe()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        IReadOnlyList<string> got = [];
        var started = false;
        var outcome = await ShareFlow.RunAsync(OneImage(), inbox, p => { got = p; return Task.FromResult(true); }, () => started = true);
        Assert.Equal(ShareOutcome.HandedOff, outcome);
        Assert.Equal("shot.png", Path.GetFileName(Assert.Single(got)));
        Assert.False(started);
    }

    [Fact]
    public async Task WithNoAppListeningItStartsTheApp()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var started = false;
        var outcome = await ShareFlow.RunAsync(OneImage(), inbox, _ => Task.FromResult(false), () => started = true);
        Assert.Equal(ShareOutcome.Started, outcome);
        Assert.True(started);
        Assert.Single(ShareInbox.Pending(inbox));
    }

    [Fact]
    public async Task WhenTheAppCantStartTheImagesWaitAndThePersonIsTold()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var outcome = await ShareFlow.RunAsync(OneImage(), inbox, _ => Task.FromResult(false), () => false);
        Assert.Equal(ShareOutcome.StartFailed, outcome);
        Assert.Single(ShareInbox.Pending(inbox));
        Assert.Equal("Couldn't open SampleImages. What you shared will upload the next time you open it.", ShareFlow.StartFailedMessage);
        Assert.Equal("Couldn't receive what you shared. Try sharing it again.", ShareFlow.FailedMessage);
    }

    [Fact]
    public void TheAppIsStartedAsAShareSoItDoesntOpenTheFlyout()
    {
        Assert.Equal("--share", ShareFlow.AppArgument);
        Assert.Equal(App.ShareSignal, App.SignalFor([ShareFlow.AppArgument]));
        Assert.Equal(App.OpenSignal, App.SignalFor([]));
        Assert.NotEqual(App.OpenSignal, App.ShareSignal);
    }
}

public class StalePartialShareTests
{
    [Fact]
    public void PartialSharesOlderThanTenMinutesAreDeleted()
    {
        using var inboxFolder = new TempFolder();
        var inbox = inboxFolder.Path;
        var now = DateTime.UtcNow;
        var old = Directory.CreateDirectory(Path.Combine(inbox, "a" + ShareInbox.PartialSuffix));
        var fresh = Directory.CreateDirectory(Path.Combine(inbox, "b" + ShareInbox.PartialSuffix));
        var complete = Directory.CreateDirectory(Path.Combine(inbox, "c"));
        old.LastWriteTimeUtc = now.AddMinutes(-11);
        complete.LastWriteTimeUtc = now.AddMinutes(-60);
        Assert.Equal(1, ShareInbox.RemoveStalePartials(inbox, now));
        Assert.False(old.Exists && Directory.Exists(old.FullName));
        Assert.True(Directory.Exists(fresh.FullName));
        Assert.True(Directory.Exists(complete.FullName));
        Assert.Equal(0, ShareInbox.RemoveStalePartials(Path.Combine(inbox, "missing"), now));
    }
}

public class ShareInFlightTests
{
    [Fact]
    public async Task AShareStillUploadingIsNotIngestedAgain()
    {
        using var h = await AppHarness.CreateAsync(token: "dev");
        var inbox = Path.Combine(h.Root, "share");
        var folder = Path.Combine(inbox, "abc");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "shot.png");
        File.WriteAllBytes(path, FixtureImages.Image("in flight"));
        h.Model.Start();
        var first = h.Model.IngestSharedAsync([path], inbox);
        Assert.Equal(0, await h.Model.IngestSharedAsync([path], inbox));
        Assert.Equal(1, await first);
        await h.Model.StopAsync();
    }
}

public class PackagedStartTests
{
    const string Package = "com.meezer.capturesampleimages_1.0.0.0_neutral__1t4w42cy35w86";

    [Fact]
    public void AnAppStartedInsideThePackageRelaunchesOutsideItOnce()
    {
        // 1.0.0's package (Executable="Capture.exe") can start the app inside the package: it can't refresh
        // the package from there, and the hooks it starts would inherit the identity.
        Assert.True(App.RelaunchOutsidePackage(Package, []));
        Assert.Equal(["--share", App.RelaunchedArgument], App.RelaunchArguments(["--share"]));
        Assert.False(App.RelaunchOutsidePackage(Package, [App.RelaunchedArgument]));   // never loops
        Assert.False(App.RelaunchOutsidePackage(null, []));
    }
}

public class ShareGoneTests
{
    [Fact]
    public async Task ASharedFileAlreadyDeletedIsNotIngested()
    {
        using var h = await AppHarness.CreateAsync(token: "dev");
        var inbox = Path.Combine(h.Root, "share");
        h.Model.Start();
        Assert.Equal(0, await h.Model.IngestSharedAsync([Path.Combine(inbox, "gone", "shot.png")], inbox));
        await h.Model.StopAsync();
    }
}
