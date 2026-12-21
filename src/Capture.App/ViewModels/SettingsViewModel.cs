using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using Capture.Core.Api;
using Capture.Core.Settings;
using Capture.Core.Startup;

namespace Capture.App.ViewModels;

/// <summary>The Settings window (BEHAVIOR.md §10.1, direction S3): Account, Capture, Shortcut and General tabs.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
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

    // --- Tabs, and what every tab shares ----------------------------------------------------

    public SettingsTab Tab
    {
        get => model.Settings.SettingsTab;
        set { if (model.Settings.SettingsTab != value) { model.Settings.SettingsTab = value; OnPropertyChanged(); } }
    }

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
