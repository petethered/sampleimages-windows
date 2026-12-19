using System.Collections.ObjectModel;
using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Capture.Core.Api;
using Capture.Core.Hotkey;
using Capture.Core.Settings;
using Capture.Core.Startup;

namespace Capture.App.ViewModels;

/// <summary>The Settings window (BEHAVIOR.md §10.1, direction S3): Account, Capture, Shortcut and General tabs.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string DeviceHint = "How this PC appears in your devices on the web.";
    public const string SignOutHint = "Removes this PC's sign-in from Credential Manager. To remove it from your account too, sign it out on the web under Settings → Devices.";
    public const string SignedOutHint = "Sign in to upload your captures and get their links.";
    public const string DataHint = "The newest 50 are kept on this PC; everything is on the web.";
    public const string PinHint = "Pin SampleImages so it's always in the taskbar corner: drag its icon out of the ^ overflow next to the clock.";
    public const string AlwaysSkippedHint = "Password managers are always skipped.";
    public const string NoAppsHint = "No apps. Password managers are always skipped.";
    public const string BrowserHint = "Works with Edge, Chrome, Firefox and most other browsers. Turn this off to keep only the app and window title.";
    public const string NoOcrLanguages = "No text-recognition languages are installed. Add one in Windows Settings → Time & language → Language & region.";
    public const string ShortcutHint = "Opens Snipping Tool, then copies once the upload finishes.";
    public const string OcrHint = "Text in your captures is read on this PC in this language, so you can search for it.";

    readonly AppModel model;
    readonly ILoginItem login;
    readonly Action<string> openFolder;
    readonly string home;
    readonly Func<string?> pickApp;
    readonly Func<string, string?> appName;
    readonly IReadOnlyList<string> ocrLanguages;

    /// <param name="pickApp">Asks for an app (a .exe path); null when the user cancels.</param>
    /// <param name="appName">A process name's display name, or null when the app isn't found; slow, so it runs in the background.</param>
    /// <param name="ocrLanguages">The language(s) OCR reads in.</param>
    public SettingsViewModel(AppModel model, ILoginItem login, string dataFolder, Action<string> openFolder, string? home = null,
        Func<string?>? pickApp = null, Func<string, string?>? appName = null, IReadOnlyList<string>? ocrLanguages = null)
    {
        this.model = model; this.login = login; this.openFolder = openFolder;
        this.pickApp = pickApp ?? (() => null);
        this.appName = appName ?? (_ => null);
        this.ocrLanguages = ocrLanguages ?? [];
        ExcludedApps = [.. model.Settings.ExcludedBundleIDs.Select(p => new ExcludedApp(p, p, Found: true))];
        NamesLoaded = LoadNamesAsync();
        DeviceName = model.Settings.DeviceName ?? ApiClient.DefaultDeviceName;
        this.home = home ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        DataFolder = dataFolder;
        model.PropertyChanged += OnModelChanged;
    }

    // --- Tabs -----------------------------------------------------------------------------

    public SettingsTab Tab
    {
        get => model.Settings.SettingsTab;
        set { if (model.Settings.SettingsTab != value) { model.Settings.SettingsTab = value; OnPropertyChanged(); } }
    }

    // --- Account ----------------------------------------------------------------------------

    public bool SignedIn => model.SignedIn;

    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SignInCommand))] public partial string Email { get; set; } = "";
    [ObservableProperty, NotifyCanExecuteChangedFor(nameof(SignInCommand))] public partial string Password { get; set; } = "";
    [ObservableProperty] public partial string DeviceName { get; set; } = ApiClient.DefaultDeviceName;

    public string SignInLabel => model.SignInBusy ? "Signing in…" : "Sign in";
    public string? SignInError => model.SignInError;

    /// <summary>The email's first letter, for the accent circle.</summary>
    public string Initial => model.Account?.Email is { Length: > 0 } e ? e[..1].ToUpperInvariant() : "";
    public string AccountEmail => model.Account?.Email is { Length: > 0 } e ? e : "Signed in (offline)";
    public bool Verified => model.Account?.EmailVerified ?? false;
    public string AccountStatus => (Verified ? "Verified" : "Not verified yet: check your inbox") + (model.Live ? " · live updates on" : "");

    public const string LiveOnHint = "On: captures from your other devices appear in the tray as they're made.";
    public const string LiveOffHint = "Off: they'll appear when SampleImages next connects.";
    public string LiveHint => model.Live ? LiveOnHint : LiveOffHint;

    bool CanSignIn() => !model.SignInBusy && !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrEmpty(Password);

    [RelayCommand(CanExecute = nameof(CanSignIn))]
    async Task SignInAsync()
    {
        if (await model.SignInAsync(Email, Password, DeviceName))
        {
            Password = "";
            model.Settings.DeviceName = DeviceName;
        }
    }

    [RelayCommand]
    void SignOut() => model.SignOut();

    // --- Capture ------------------------------------------------------------------------------

    /// <summary>"Screenshots and copied images": on means not paused.</summary>
    public bool CaptureEnabled
    {
        get => !model.Paused;
        set { model.Paused = !value; OnPropertyChanged(); }
    }

    public FolderWatchMode FolderWatch
    {
        get => model.Settings.FolderWatch;
        set
        {
            model.Settings.FolderWatch = value;
            model.Folder.Apply(value);
            OnPropertyChanged();
            OnPropertyChanged(nameof(FolderHint));
        }
    }

    /// <summary>"{path} · watching", with the home folder as ~.</summary>
    public string FolderHint =>
        $"{Abbreviate(model.Folder.Path ?? "Screenshots folder")} · {(model.Folder.Watching ? "watching" : "not watching")}";

    public ObservableCollection<ExcludedApp> ExcludedApps { get; }

    /// <summary>Done once every app's readable name has been looked up (tests wait on it).</summary>
    public Task NamesLoaded { get; }

    async Task LoadNamesAsync()
    {
        var processes = ExcludedApps.Select(a => a.Process).ToList();
        var names = await Task.Run(() => processes.Select(p => (Process: p, Name: appName(p))).ToList());
        foreach (var (process, name) in names)
        {
            var i = IndexOf(process);
            if (i >= 0) ExcludedApps[i] = new ExcludedApp(process, name ?? process, name is not null);
        }
    }

    public string ExcludedHint => ExcludedApps.Count == 0 ? NoAppsHint : AlwaysSkippedHint;

    /// <summary>Saved at once; its readable name follows from a background lookup.</summary>
    [RelayCommand]
    async Task AddAppAsync()
    {
        if (pickApp() is not { Length: > 0 } path) return;
        var process = Path.GetFileNameWithoutExtension(path);
        if (process.Length == 0 || ExcludedApps.Any(a => string.Equals(a.Process, process, StringComparison.OrdinalIgnoreCase))) return;
        ExcludedApps.Add(new ExcludedApp(process, process, Found: true));
        SaveExcluded();
        var name = await Task.Run(() => appName(process));
        var i = IndexOf(process);
        if (i >= 0 && name is not null) ExcludedApps[i] = new ExcludedApp(process, name, true);
    }

    [RelayCommand]
    void RemoveApp(ExcludedApp app)
    {
        if (ExcludedApps.Remove(app)) SaveExcluded();
    }

    int IndexOf(string process) => ExcludedApps.ToList().FindIndex(a => a.Process == process);

    void SaveExcluded()
    {
        model.Settings.ExcludedBundleIDs = [.. ExcludedApps.Select(a => a.Process)];
        OnPropertyChanged(nameof(ExcludedHint));
    }

    /// <summary>"Read page addresses from browsers".</summary>
    public bool BrowserAddresses
    {
        get => model.Settings.BrowserAddresses;
        set { model.Settings.BrowserAddresses = value; OnPropertyChanged(); }
    }

    // --- Shortcut -----------------------------------------------------------------------------

    /// <summary>The recorder is listening for a key press (the shortcut itself is suspended meanwhile).</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShortcutText), nameof(RecorderName), nameof(CanClear), nameof(ShortcutProblem))]
    public partial bool Recording { get; private set; }

    /// <summary>What the last recording attempt ran into: a shortcut another app holds, or one Windows uses.</summary>
    [ObservableProperty, NotifyPropertyChangedFor(nameof(ShortcutProblem))] public partial string? ShortcutError { get; private set; }

    /// <summary>Shown in red under the recorder: the last attempt's problem, or a shortcut taken at launch.</summary>
    public string? ShortcutProblem => ShortcutError ?? (Recording ? null : model.HotkeyNotice);

    /// <summary>The Mac's recorder labels.</summary>
    public string ShortcutText => Recording ? "Press the new shortcut…" : model.Settings.Hotkey?.Display ?? "Not set";

    /// <summary>Screen readers hear the shortcut too, not only the row's name.</summary>
    public string RecorderName => $"Capture shortcut, {ShortcutText}";

    /// <summary>"Clear" shows when a shortcut is set and the recorder isn't listening.</summary>
    public bool CanClear => !Recording && model.Settings.Hotkey is not null;

    /// <summary>Shortcuts Windows or every app relies on: registering one would break it everywhere.</summary>
    static readonly HashSet<KeyCombo> Reserved =
    [
        new(ModifierKeys.Alt, 0x73), new(ModifierKeys.Alt, 0x09), new(ModifierKeys.Control, 0x1B),
        new(ModifierKeys.Control, 0x43), new(ModifierKeys.Control, 0x56), new(ModifierKeys.Control, 0x58),
        new(ModifierKeys.Control, 0x5A), new(ModifierKeys.Control, 0x41),
    ];

    /// <summary>Starts listening; clicking again while listening cancels, as on the Mac.</summary>
    [RelayCommand]
    void StartRecording()
    {
        if (Recording)
        {
            StopRecording();
            return;
        }
        ShortcutError = null;
        model.SuspendHotkey();
        Recording = true;
    }

    void ShortcutChanged()
    {
        OnPropertyChanged(nameof(ShortcutText));
        OnPropertyChanged(nameof(RecorderName));
        OnPropertyChanged(nameof(CanClear));
        OnPropertyChanged(nameof(ShortcutProblem));
    }

    /// <summary>
    /// A key press while recording. Esc cancels; a modifier on its own, or a key without Ctrl, Alt
    /// or Win, keeps listening (false). Anything else is tried as the new shortcut.
    /// </summary>
    public bool RecordKey(int virtualKey, ModifierKeys modifiers)
    {
        if (!Recording) return false;
        if (virtualKey == 0x1B && modifiers == ModifierKeys.None)
        {
            StopRecording();
            return true;
        }
        if (KeyCombo.FromKeyEvent(virtualKey, modifiers) is not { } combo) return false;
        if (Reserved.Contains(combo))
        {
            ShortcutError = $"{combo.Display} is used by Windows. Choose another shortcut.";
            return false;
        }
        Recording = false;
        ShortcutError = model.SetHotkey(combo);
        ShortcutChanged();
        return true;
    }

    /// <summary>Focus left the recorder: put the saved shortcut back.</summary>
    public void StopRecording()
    {
        if (!Recording) return;
        Recording = false;
        model.ResumeHotkey();
    }

    [RelayCommand]
    void ClearShortcut()
    {
        Recording = false;
        ShortcutError = model.SetHotkey(null);
        ShortcutChanged();
    }

    /// <summary>"It copies": what Ctrl+Shift+4 puts on the clipboard once its upload finishes.</summary>
    public HotkeyCopies ItCopies
    {
        get => model.Settings.ControlShift4Copies;
        set
        {
            model.Settings.ControlShift4Copies = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ItCopiesHint));
        }
    }

    public string ItCopiesHint => ItCopies switch
    {
        HotkeyCopies.ShareLink => "Shares the capture, then copies its public link.",
        HotkeyCopies.AiPaste => "The link plus the text in the image, ready to paste to Claude.",
        _ => "Private unless the capture is shared.",
    };

    // --- General ----------------------------------------------------------------------------

    /// <summary>Read back from Windows each time: Task Manager can turn it off.</summary>
    public bool LaunchAtLogin
    {
        get => login.IsEnabled;
        set { login.SetEnabled(value); OnPropertyChanged(); }
    }

    public string OcrLanguagesText => ocrLanguages.Count == 0 ? NoOcrLanguages : string.Join(", ", ocrLanguages);

    public string DataFolder { get; }
    public string DataFolderDisplay => Abbreviate(DataFolder);

    // --- Updates (General) -------------------------------------------------------------------

    public const string NotInstalledNote = "Updates work in the installed app.";

    public bool CheckUpdates
    {
        get => model.Updates.AutomaticallyChecks;
        set { model.Updates.AutomaticallyChecks = value; OnPropertyChanged(); }
    }

    /// <summary>A development build has nothing to update, so its checkbox and button are off.</summary>
    public bool CanCheckForUpdates => model.Updates.Installed;

    public string UpdateHint => model.Updates.Installed
        ? $"You're on SampleImages {model.Updates.CurrentVersion}."
        : $"You're on SampleImages {model.Updates.CurrentVersion}. {NotInstalledNote}";

    [RelayCommand]
    Task CheckNow() => model.Updates.CheckNowAsync();

    [RelayCommand]
    void ShowInExplorer() => openFolder(DataFolder);

    /// <summary>Re-reads what the OS owns (launch at login, the folder) when the window shows.</summary>
    public void Reload()
    {
        ShortcutError = null;
        OnPropertyChanged(nameof(Tab));
        OnPropertyChanged(nameof(LaunchAtLogin));
        OnPropertyChanged(nameof(FolderHint));
        OnPropertyChanged(nameof(CaptureEnabled));
    }

    string Abbreviate(string path) =>
        path.StartsWith(home, StringComparison.OrdinalIgnoreCase) && (path.Length == home.Length || path[home.Length] == '\\')
            ? "~" + path[home.Length..] : path;

    void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(AppModel.SignInBusy):
                OnPropertyChanged(nameof(SignInLabel));
                SignInCommand.NotifyCanExecuteChanged();
                break;
            case nameof(AppModel.SignInError):
                OnPropertyChanged(nameof(SignInError));
                break;
            case nameof(AppModel.SignedIn):
                OnPropertyChanged(nameof(SignedIn));
                break;
            case nameof(AppModel.Account):
                OnPropertyChanged(nameof(Initial));
                OnPropertyChanged(nameof(AccountEmail));
                OnPropertyChanged(nameof(Verified));
                OnPropertyChanged(nameof(AccountStatus));
                break;
            case nameof(AppModel.HotkeyNotice):
                OnPropertyChanged(nameof(ShortcutProblem));
                break;
            case nameof(AppModel.Live):
                OnPropertyChanged(nameof(AccountStatus));
                OnPropertyChanged(nameof(LiveHint));
                break;
            case nameof(AppModel.Paused):
                OnPropertyChanged(nameof(CaptureEnabled));
                break;
        }
    }
}

/// <summary>An app in "Never capture from": the process name that's stored, and the name that's shown.</summary>
/// <param name="Found">False when the app wasn't found on this PC (it's still skipped if it appears).</param>
public sealed record ExcludedApp(string Process, string Name, bool Found)
{
    public string RemoveTip => $"Remove {Name}";
    /// <summary>Shown after the name: " · not found" when the app isn't on this PC.</summary>
    public string? Note => Found ? null : " · not found";
}
