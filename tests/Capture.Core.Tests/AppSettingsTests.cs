using Capture.Core.Hotkey;
using Capture.Core.Settings;

namespace Capture.Core.Tests;

public sealed class AppSettingsTests : IDisposable
{
    readonly string dir = Directory.CreateTempSubdirectory("capture-settings-").FullName;
    string FreshPath() => Path.Combine(dir, $"settings-{Guid.NewGuid():N}.json");
    public void Dispose() => Directory.Delete(dir, recursive: true);

    [Fact]
    public void DefaultsAreSpecValues()
    {
        var s = AppSettings.Load(FreshPath());
        Assert.Equal(new Uri("https://api.sampleimages.com"), s.ApiBase);
        Assert.Equal(new Uri("https://sampleimages.com"), AppSettings.WebBase);
        Assert.False(s.Paused);
        Assert.Equal(HotkeyCopies.DefaultLink, s.ControlShift4Copies);
        Assert.Equal(FolderWatchMode.Auto, s.FolderWatch);
        Assert.Equal(SettingsTab.Account, s.SettingsTab);
        Assert.Equal(
            ["1Password", "Bitwarden", "KeePass", "KeePassXC", "Dashlane", "Enpass", "NordPass", "RoboForm", "CredentialUIBroker"],
            s.ExcludedBundleIDs);
    }

    [Fact]
    public void RoundTrips()
    {
        var path = FreshPath();
        var s = AppSettings.Load(path);
        s.Paused = true;
        s.ControlShift4Copies = HotkeyCopies.AiPaste;
        s.FolderWatch = FolderWatchMode.Off;
        s.ExcludedBundleIDs = ["Vault"];
        s.SettingsTab = SettingsTab.General;

        var reloaded = AppSettings.Load(path);
        Assert.True(reloaded.Paused);
        Assert.Equal(HotkeyCopies.AiPaste, reloaded.ControlShift4Copies);
        Assert.Equal(FolderWatchMode.Off, reloaded.FolderWatch);
        Assert.Equal(["Vault"], reloaded.ExcludedBundleIDs);
        Assert.Equal(SettingsTab.General, reloaded.SettingsTab);
    }

    [Fact]
    public void ApiBaseOverride()
    {
        var path = FreshPath();
        File.WriteAllText(path, """{"apiBase":"http://localhost:8011"}""");
        Assert.Equal(new Uri("http://localhost:8011"), AppSettings.Load(path).ApiBase);
    }

    [Fact]
    public void StoredWithTheMacsKeysAndValues()
    {
        var path = FreshPath();
        var s = AppSettings.Load(path);
        s.ControlShift4Copies = HotkeyCopies.ShareLink;
        var json = File.ReadAllText(path);
        Assert.Contains("\"controlShift4Copies\": \"shareLink\"", json);
        Assert.Contains("\"folderWatch\": \"auto\"", json);
        Assert.Contains("\"excludedBundleIDs\"", json);
    }

    [Fact]
    public void FirstRunDoneDefaultsFalseAndPersists()
    {
        var path = FreshPath();
        Assert.False(AppSettings.Load(path).FirstRunDone);
        AppSettings.Load(path).FirstRunDone = true;
        Assert.True(AppSettings.Load(path).FirstRunDone);
    }

    [Fact]
    public void UnreadableFileGivesDefaults()
    {
        var path = FreshPath();
        File.WriteAllText(path, "{not json");
        var s = AppSettings.Load(path);
        Assert.False(s.Paused);
        Assert.Equal(KeyCombo.Default, s.Hotkey);
    }

    [Fact]
    public void UnknownValuesFallBackPerKey()
    {
        var path = FreshPath();
        File.WriteAllText(path, """{"paused":true,"folderWatch":"sometimes","controlShift4Copies":7}""");
        var s = AppSettings.Load(path);
        Assert.True(s.Paused);
        Assert.Equal(FolderWatchMode.Auto, s.FolderWatch);
        Assert.Equal(HotkeyCopies.DefaultLink, s.ControlShift4Copies);
    }

    [Fact]
    public void BrowserAddressesDefaultsOnAndRoundTrips()
    {
        var path = FreshPath();
        var s = AppSettings.Load(path);
        Assert.True(s.BrowserAddresses);
        s.BrowserAddresses = false;
        Assert.False(AppSettings.Load(path).BrowserAddresses);
    }
}

public class AppSettingsUpdateTests
{
    [Fact]
    public void UpdateSettingsDefaultAndRoundTrip()
    {
        var dir = Fixtures.TempDir();
        var path = Path.Combine(dir, "settings.json");
        var s = Capture.Core.Settings.AppSettings.Load(path);
        Assert.True(s.CheckUpdates);
        Assert.Null(s.LastUpdateCheck);
        s.CheckUpdates = false;
        s.LastUpdateCheck = DateTimeOffset.FromUnixTimeSeconds(1_797_000_000);
        var again = Capture.Core.Settings.AppSettings.Load(path);
        Assert.False(again.CheckUpdates);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1_797_000_000), again.LastUpdateCheck);
        Directory.Delete(dir, true);
    }

    [Fact]
    public void NonsenseValuesFallBackInsteadOfFailingTheLaunch()
    {
        var path = FreshPath();
        File.WriteAllText(path, """{"lastUpdateCheck": 99999999999999999, "hotkey": {"keyCode": 65, "modifiers": 4}, "excludedBundleIDs": ["a", null]}""");
        var s = AppSettings.Load(path);
        Assert.Null(s.LastUpdateCheck);
        Assert.Equal(KeyCombo.Default, s.Hotkey);
        Assert.DoesNotContain(null, s.ExcludedBundleIDs);
    }

    [Theory]
    [InlineData("https://api.dev.example", true)]
    [InlineData("http://localhost:8011", true)]
    [InlineData("http://127.0.0.1:8011", true)]
    [InlineData("http://api.example.com", false)]
    [InlineData("ftp://api.example.com", false)]
    public void ApiBaseOverrideMustBeHttpsOrThisPC(string value, bool accepted)
    {
        var path = FreshPath();
        File.WriteAllText(path, $$"""{"apiBase": "{{value}}"}""");
        Assert.Equal(accepted ? new Uri(value) : AppSettings.DefaultApiBase, AppSettings.Load(path).ApiBase);
    }

    [Fact]
    public async Task SavesFromManyThreadsDontCollide()
    {
        var s = AppSettings.Load(FreshPath());
        var errors = 0;
        var before = Log.Sink;
        Log.Sink = new CountingSink(() => Interlocked.Increment(ref errors));
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 40).Select(i => Task.Run(() => s.Paused = i % 2 == 0)));
        }
        finally { Log.Sink = before; }
        Assert.Equal(0, errors);
    }

    sealed class CountingSink(Action onError) : ILogSink
    {
        public void Write(LogLevel level, string line) { if (line.Contains("settings not saved")) onError(); }
    }
}
