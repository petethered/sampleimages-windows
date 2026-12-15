using Capture.App.ViewModels;
using Capture.Core.Api;
using Capture.Core.Settings;
using Capture.Core.Startup;
using Capture.Core.Tests;

namespace Capture.App.Tests;

public sealed class FakeLoginItem : ILoginItem
{
    public bool Enabled { get; set; }
    /// <summary>Task Manager has it disabled: turning it on doesn't stick.</summary>
    public bool Blocked { get; set; }
    public bool IsEnabled => Enabled;
    public void SetEnabled(bool on) { if (!Blocked) Enabled = on; }
}

public class SettingsViewModelTests
{
    static async Task<(AppHarness, SettingsViewModel, FakeLoginItem, List<string>)> Create(string? token = null, FakeApi? api = null,
        Func<string?>? pickApp = null, IReadOnlyList<string>? languages = null, FakeHotkey? hotkey = null)
    {
        var h = await AppHarness.CreateAsync(api, token, hotkey: hotkey, snips: hotkey is null ? null : new FakeSnipLauncher());
        var login = new FakeLoginItem();
        var opened = new List<string>();
        var vm = new SettingsViewModel(h.Model, login, @"C:\Users\test\AppData\Local\Capture", opened.Add, home: @"C:\Users\test",
            pickApp: pickApp, appName: p => p == "KeePass" ? "KeePass Password Safe" : null, ocrLanguages: languages ?? ["English (United States)"]);
        await vm.NamesLoaded;
        return (h, vm, login, opened);
    }

    [Fact]
    public async Task SignInDisabledUntilBothFields()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.False(vm.SignInCommand.CanExecute(null));
        vm.Email = "a@b.c";
        Assert.False(vm.SignInCommand.CanExecute(null));
        vm.Password = "pw";
        Assert.True(vm.SignInCommand.CanExecute(null));
        vm.Email = "  ";
        Assert.False(vm.SignInCommand.CanExecute(null));
    }

    [Fact]
    public async Task BusyLabelAndPasswordClearedOnSuccess()
    {
        var gate = new TaskCompletionSource();
        var (h, vm, _, _) = await Create(api: new FakeApi { Me = () => new Account("a@b.c", true) });
        using var _h = h;
        Assert.Equal("Sign in", vm.SignInLabel);
        vm.Email = "a@b.c";
        vm.Password = "pw";
        await vm.SignInCommand.ExecuteAsync(null);
        Assert.Equal("", vm.Password);
        Assert.True(vm.SignedIn);
        Assert.Equal("Sign in", vm.SignInLabel);
        h.Model.SignInBusy = true;
        Assert.Equal("Signing in…", vm.SignInLabel);
        Assert.False(vm.SignInCommand.CanExecute(null));
    }

    [Fact]
    public async Task SignInErrorIsShownAndPasswordKept()
    {
        var (h, vm, _, _) = await Create(api: new FakeApi { SignIn = () => throw new ApiException(ApiErrorKind.InvalidLogin, 401) });
        using var _h = h;
        vm.Email = "a@b.c";
        vm.Password = "bad";
        await vm.SignInCommand.ExecuteAsync(null);
        Assert.Equal("That email and password don't match an account.", vm.SignInError);
        Assert.Equal("bad", vm.Password);
    }

    [Fact]
    public async Task AccountHeader()
    {
        var (h, vm, _, _) = await Create(token: "t", api: new FakeApi { Me = () => new Account("pete@example.com", false) });
        using var _h = h;
        await h.Model.LoadAccountAsync();
        Assert.Equal("P", vm.Initial);
        Assert.Equal("pete@example.com", vm.AccountEmail);
        Assert.Equal("Not verified yet: check your inbox", vm.AccountStatus);
        h.Model.Account = new Account("", true);
        Assert.Equal("Signed in (offline)", vm.AccountEmail);
        Assert.Equal("Verified", vm.AccountStatus);
        vm.SignOutCommand.Execute(null);
        Assert.False(vm.SignedIn);
    }

    [Fact]
    public async Task AccountCopy()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.StartsWith("Windows · ", vm.DeviceName);
        Assert.Equal("How this PC appears in your devices on the web.", SettingsViewModel.DeviceHint);
        Assert.Equal("Removes this PC's sign-in from Credential Manager. To remove it from your account too, sign it out on the web under Settings → Devices.",
            SettingsViewModel.SignOutHint);
        Assert.Equal("The newest 50 are kept on this PC; everything is on the web.", SettingsViewModel.DataHint);
        Assert.Equal("Sign in to upload your captures and get their links.", SettingsViewModel.SignedOutHint);
    }

    [Fact]
    public async Task FolderHintAbbreviatesHome()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        h.Folder.Apply(FolderWatchMode.Auto);
        Assert.Equal(@"~\Pictures\Screenshots · watching", vm.FolderHint);
        vm.FolderWatch = FolderWatchMode.Off;
        Assert.Equal(FolderWatchMode.Off, h.Settings.FolderWatch);
        Assert.Equal(FolderWatchMode.Off, h.Folder.Mode);
        Assert.Equal(@"~\Pictures\Screenshots · not watching", vm.FolderHint);
    }

    [Fact]
    public async Task CaptureSwitchIsTheOppositeOfPaused()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.True(vm.CaptureEnabled);
        vm.CaptureEnabled = false;
        Assert.True(h.Model.Paused);
    }

    [Fact]
    public async Task LaunchAtLoginReadsBack()
    {
        var (h, vm, login, _) = await Create();
        using var _h = h;
        Assert.False(vm.LaunchAtLogin);
        vm.LaunchAtLogin = true;
        Assert.True(login.Enabled);
        Assert.True(vm.LaunchAtLogin);
        login.Blocked = true;
        vm.LaunchAtLogin = false;
        Assert.True(vm.LaunchAtLogin);   // read back from the OS, not what was asked
    }

    [Fact]
    public async Task TabIsRemembered()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.Equal(SettingsTab.Account, vm.Tab);
        vm.Tab = SettingsTab.General;
        Assert.Equal(SettingsTab.General, AppSettings.Load(Path.Combine(h.Root, "settings.json")).SettingsTab);
    }

    [Fact]
    public async Task ShowInExplorerOpensTheDataFolder()
    {
        var (h, vm, _, opened) = await Create();
        using var _h = h;
        vm.ShowInExplorerCommand.Execute(null);
        Assert.Equal([@"C:\Users\test\AppData\Local\Capture"], opened);
        Assert.Equal(@"~\AppData\Local\Capture", vm.DataFolderDisplay);
    }

    [Fact]
    public async Task ExcludedAppsShowTheirNames()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.Contains(vm.ExcludedApps, a => a.Process == "KeePass" && a.Name == "KeePass Password Safe");
        Assert.Contains(vm.ExcludedApps, a => a.Process == "Bitwarden" && a.Name == "Bitwarden" && !a.Found);
        Assert.True(vm.ExcludedApps.Single(a => a.Process == "KeePass").Found);
    }

    [Fact]
    public async Task RemovingAnAppSavesTheList()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        vm.RemoveAppCommand.Execute(vm.ExcludedApps.Single(a => a.Process == "KeePass"));
        Assert.DoesNotContain("KeePass", h.Model.Settings.ExcludedBundleIDs);
        Assert.DoesNotContain(vm.ExcludedApps, a => a.Process == "KeePass");
        Assert.Equal("Remove KeePass Password Safe", new ExcludedApp("KeePass", "KeePass Password Safe", true).RemoveTip);
    }

    [Fact]
    public async Task AddingAnAppSavesItOnce()
    {
        var picks = new Queue<string?>([@"C:\Program Files\Vault\Vault.exe", @"C:\Other\VAULT.EXE", null]);
        var (h, vm, _, _) = await Create(pickApp: () => picks.Dequeue());
        using var _h = h;
        await vm.AddAppCommand.ExecuteAsync(null);
        await vm.AddAppCommand.ExecuteAsync(null);
        await vm.AddAppCommand.ExecuteAsync(null);
        Assert.Single(h.Model.Settings.ExcludedBundleIDs, p => p.Equals("Vault", StringComparison.OrdinalIgnoreCase));
        Assert.Single(vm.ExcludedApps, a => a.Process == "Vault");
    }

    [Fact]
    public async Task EmptyListShowsTheAlwaysSkippedHint()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.Equal("Password managers are always skipped.", vm.ExcludedHint);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        foreach (var app in vm.ExcludedApps.ToList()) vm.RemoveAppCommand.Execute(app);
        Assert.Empty(h.Model.Settings.ExcludedBundleIDs);
        Assert.Equal("No apps. Password managers are always skipped.", vm.ExcludedHint);
        Assert.Contains(nameof(SettingsViewModel.ExcludedHint), changed);
    }

    [Fact]
    public async Task BrowserAddressesToggleSaves()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.True(vm.BrowserAddresses);
        vm.BrowserAddresses = false;
        Assert.False(h.Model.Settings.BrowserAddresses);
    }

    [Fact]
    public async Task LanguagesListed()
    {
        var (h, vm, _, _) = await Create(languages: ["English (United States)", "Deutsch (Deutschland)"]);
        using var _h = h;
        Assert.Equal("English (United States), Deutsch (Deutschland)", vm.OcrLanguagesText);
    }

    [Fact]
    public async Task LanguagesHintWhenNoneInstalled()
    {
        var (h, vm, _, _) = await Create(languages: []);
        using var _h = h;
        Assert.Equal(SettingsViewModel.NoOcrLanguages, vm.OcrLanguagesText);
    }

    [Fact]
    public async Task DeviceNameKeptAfterSignIn()
    {
        var (h, vm, _, _) = await Create(api: new FakeApi { Me = () => new Account("a@b.c", true) });
        using var _h = h;
        vm.Email = "a@b.c";
        vm.Password = "pw";
        vm.DeviceName = "Studio PC";
        await vm.SignInCommand.ExecuteAsync(null);
        Assert.Equal("Studio PC", h.Model.Settings.DeviceName);
        var (h2, again, _, _) = await Create();
        using var _h2 = h2;
        h2.Model.Settings.DeviceName = "Studio PC";
        Assert.Equal("Studio PC", new SettingsViewModel(h2.Model, new FakeLoginItem(), "C:\\x", _ => { }).DeviceName);
        Assert.Equal(ApiClient.DefaultDeviceName, again.DeviceName);
    }

    [Fact]
    public async Task NamesAreLookedUpInTheBackground()
    {
        // Opening Settings must not wait on process and registry lookups.
        using var h = await AppHarness.CreateAsync(null, null);
        using var gate = new ManualResetEventSlim(false);
        var vm = new SettingsViewModel(h.Model, new FakeLoginItem(), "C:\\x", _ => { }, appName: p => { gate.Wait(); return "Named " + p; });
        Assert.Equal("KeePass", vm.ExcludedApps.Single(a => a.Process == "KeePass").Name);
        gate.Set();
        await vm.NamesLoaded;
        Assert.Equal("Named KeePass", vm.ExcludedApps.Single(a => a.Process == "KeePass").Name);
    }

    [Fact]
    public async Task LiveUpdatesShownWhileConnected()
    {
        var (h, vm, _, _) = await Create(token: "dev", api: new FakeApi { Me = () => new Account("a@b.c", true) });
        using var _h = h;
        h.Model.Account = new Account("a@b.c", true);
        Assert.Equal("Verified", vm.AccountStatus);
        Assert.Equal(SettingsViewModel.LiveOffHint, vm.LiveHint);
        var changed = new List<string?>();
        vm.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        h.Model.Live = true;
        Assert.Equal("Verified · live updates on", vm.AccountStatus);
        Assert.Equal("On: captures from your other devices appear in the tray as they're made.", vm.LiveHint);
        Assert.Contains(nameof(SettingsViewModel.AccountStatus), changed);
        Assert.Contains(nameof(SettingsViewModel.LiveHint), changed);
        Assert.Equal("Off: they'll appear when SampleImages next connects.", SettingsViewModel.LiveOffHint);
    }

    // --- Shortcut tab --------------------------------------------------------------------

    const int VkS = 0x53, VkEsc = 0x1B, VkCtrl = 0x11;
    static readonly Capture.Core.Hotkey.ModifierKeys CtrlAlt = Capture.Core.Hotkey.ModifierKeys.Control | Capture.Core.Hotkey.ModifierKeys.Alt;

    [Fact]
    public async Task RecorderShowsCurrentShortcut()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.Equal("Ctrl+Shift+4", vm.ShortcutText);
        vm.StartRecordingCommand.Execute(null);
        Assert.True(vm.Recording);
        Assert.Equal("Press the new shortcut…", vm.ShortcutText);
    }

    [Fact]
    public async Task RecordingSetsShortcut()
    {
        var hotkey = new FakeHotkey();
        var (h, vm, _, _) = await Create(hotkey: hotkey);
        using var _h = h;
        h.Model.Start();
        vm.StartRecordingCommand.Execute(null);
        Assert.Null(hotkey.Current); // suspended while listening
        Assert.False(vm.RecordKey(VkCtrl, Capture.Core.Hotkey.ModifierKeys.Control)); // Ctrl alone: keep listening
        Assert.True(vm.Recording);
        Assert.True(vm.RecordKey(VkS, CtrlAlt));
        Assert.False(vm.Recording);
        Assert.Equal("Ctrl+Alt+S", vm.ShortcutText);
        Assert.Equal(new Capture.Core.Hotkey.KeyCombo(CtrlAlt, VkS), h.Settings.Hotkey);
        Assert.Equal(h.Settings.Hotkey, hotkey.Current);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task TakenShortcutShowsInRed()
    {
        var hotkey = new FakeHotkey();
        hotkey.Taken.Add(new Capture.Core.Hotkey.KeyCombo(CtrlAlt, VkS));
        var (h, vm, _, _) = await Create(hotkey: hotkey);
        using var _h = h;
        h.Model.Start();
        vm.StartRecordingCommand.Execute(null);
        vm.RecordKey(VkS, CtrlAlt);
        Assert.Equal("Ctrl+Alt+S is taken by another app. Choose another shortcut in Settings.", vm.ShortcutError);
        Assert.Equal("Ctrl+Shift+4", vm.ShortcutText);
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, hotkey.Current);
        vm.StartRecordingCommand.Execute(null);
        vm.StartRecordingCommand.Execute(null); // a second click cancels, as on the Mac
        Assert.False(vm.Recording);
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, hotkey.Current);
        vm.Reload();
        Assert.Null(vm.ShortcutError);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task EscCancelsRecording()
    {
        var hotkey = new FakeHotkey();
        var (h, vm, _, _) = await Create(hotkey: hotkey);
        using var _h = h;
        h.Model.Start();
        vm.StartRecordingCommand.Execute(null);
        Assert.True(vm.RecordKey(VkEsc, Capture.Core.Hotkey.ModifierKeys.None));
        Assert.False(vm.Recording);
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, hotkey.Current);
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, h.Settings.Hotkey);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task TurnOffStoresEmpty()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        vm.ClearShortcutCommand.Execute(null);
        Assert.Null(h.Settings.Hotkey);
        Assert.Equal("Not set", vm.ShortcutText);
        Assert.Contains("\"hotkey\": \"\"", File.ReadAllText(Path.Combine(h.Root, "settings.json")));
    }

    [Fact]
    public async Task ItCopiesSaves()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.Equal(HotkeyCopies.DefaultLink, vm.ItCopies);
        vm.ItCopies = HotkeyCopies.AiPaste;
        Assert.Equal(HotkeyCopies.AiPaste, h.Settings.ControlShift4Copies);
    }

    [Theory]
    [InlineData(HotkeyCopies.DefaultLink, "Private unless the capture is shared.")]
    [InlineData(HotkeyCopies.ShareLink, "Shares the capture, then copies its public link.")]
    [InlineData(HotkeyCopies.AiPaste, "The link plus the text in the image, ready to paste to Claude.")]
    public async Task ShortcutHintByValue(HotkeyCopies copies, string hint)
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        vm.ItCopies = copies;
        Assert.Equal(hint, vm.ItCopiesHint);
        Assert.Equal("Opens Snipping Tool, then copies once the upload finishes.", SettingsViewModel.ShortcutHint);
    }

    [Fact]
    public async Task ClearShownOnlyWhenSetAndNotRecording()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.True(vm.CanClear);
        vm.StartRecordingCommand.Execute(null);
        Assert.False(vm.CanClear);
        vm.StopRecording();
        vm.ClearShortcutCommand.Execute(null);
        Assert.False(vm.CanClear);
    }

    [Theory]
    [InlineData(0x73, Capture.Core.Hotkey.ModifierKeys.Alt, "Alt+F4")]
    [InlineData(0x43, Capture.Core.Hotkey.ModifierKeys.Control, "Ctrl+C")]
    [InlineData(0x56, Capture.Core.Hotkey.ModifierKeys.Control, "Ctrl+V")]
    [InlineData(0x1B, Capture.Core.Hotkey.ModifierKeys.Control, "Ctrl+Esc")]
    public async Task ReservedShortcutsAreRefused(int vk, Capture.Core.Hotkey.ModifierKeys mods, string display)
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        vm.StartRecordingCommand.Execute(null);
        Assert.False(vm.RecordKey(vk, mods));
        Assert.True(vm.Recording);
        Assert.Equal($"{display} is used by Windows. Choose another shortcut.", vm.ShortcutError);
        Assert.Equal(Capture.Core.Hotkey.KeyCombo.Default, h.Settings.Hotkey);
    }

    [Fact]
    public async Task LaunchConflictShowsInRed()
    {
        var hotkey = new FakeHotkey();
        hotkey.Taken.Add(Capture.Core.Hotkey.KeyCombo.Default);
        var (h, vm, _, _) = await Create(hotkey: hotkey);
        using var _h = h;
        h.Model.Start();
        Assert.Equal("Ctrl+Shift+4 is taken by another app. Choose another shortcut in Settings.", vm.ShortcutProblem);
        await h.Model.StopAsync();
    }

    [Fact]
    public async Task RecorderNameIncludesTheShortcut()
    {
        var (h, vm, _, _) = await Create();
        using var _h = h;
        Assert.Equal("Capture shortcut, Ctrl+Shift+4", vm.RecorderName);
    }
}
