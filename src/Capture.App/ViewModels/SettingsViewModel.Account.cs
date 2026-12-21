using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Capture.Core.Api;

namespace Capture.App.ViewModels;

/// <summary>The Account tab: sign in and out, the account and live updates.</summary>
public sealed partial class SettingsViewModel
{
    public const string DeviceHint = "How this PC appears in your devices on the web.";
    public const string SignOutHint = "Removes this PC's sign-in from Credential Manager. To remove it from your account too, sign it out on the web under Settings → Devices.";
    public const string SignedOutHint = "Sign in to upload your captures and get their links.";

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
}
