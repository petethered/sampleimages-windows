using System.ComponentModel;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Capture.Core.Api;
using Capture.Core.Settings;
using Capture.Core.Startup;

namespace Capture.App.ViewModels;

/// <summary>The Settings window (BEHAVIOR.md §10.1, direction S3): Account, Capture and General tabs.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    public const string DeviceHint = "How this PC appears in your devices on the web.";
    public const string SignOutHint = "Removes this PC's sign-in from Credential Manager. To remove it from your account too, sign it out on the web under Settings → Devices.";
    public const string SignedOutHint = "Sign in to upload your captures and get their links.";
    public const string DataHint = "The newest 50 are kept on this PC; everything is on the web.";
    public const string PinHint = "Pin Capture so it's always in the taskbar corner: drag its icon out of the ^ overflow next to the clock.";
    public const string ExcludedHint = "Password managers are always skipped.";

    readonly AppModel model;
    readonly ILoginItem login;
    readonly Action<string> openFolder;
    readonly string home;

    public SettingsViewModel(AppModel model, ILoginItem login, string dataFolder, Action<string> openFolder, string? home = null)
    {
        this.model = model; this.login = login; this.openFolder = openFolder;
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
    public string AccountStatus => Verified ? "Verified" : "Not verified yet: check your inbox";

    bool CanSignIn() => !model.SignInBusy && !string.IsNullOrWhiteSpace(Email) && !string.IsNullOrEmpty(Password);

    [RelayCommand(CanExecute = nameof(CanSignIn))]
    async Task SignInAsync()
    {
        if (await model.SignInAsync(Email, Password, DeviceName)) Password = "";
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

    public IReadOnlyList<string> ExcludedApps => model.Settings.ExcludedBundleIDs;

    // --- General ----------------------------------------------------------------------------

    /// <summary>Read back from Windows each time: Task Manager can turn it off.</summary>
    public bool LaunchAtLogin
    {
        get => login.IsEnabled;
        set { login.SetEnabled(value); OnPropertyChanged(); }
    }

    public string DataFolder { get; }
    public string DataFolderDisplay => Abbreviate(DataFolder);

    public string Version => Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "";

    [RelayCommand]
    void ShowInExplorer() => openFolder(DataFolder);

    /// <summary>Re-reads what the OS owns (launch at login, the folder) when the window shows.</summary>
    public void Reload()
    {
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
            case nameof(AppModel.Paused):
                OnPropertyChanged(nameof(CaptureEnabled));
                break;
        }
    }
}
