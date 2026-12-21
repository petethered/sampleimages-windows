using CommunityToolkit.Mvvm.Input;

namespace Capture.App.ViewModels;

/// <summary>The General tab: launch at login, OCR languages, the data folder and updates.</summary>
public sealed partial class SettingsViewModel
{
    public const string DataHint = "The newest 50 are kept on this PC; everything is on the web.";
    public const string PinHint = "Pin SampleImages so it's always in the taskbar corner: drag its icon out of the ^ overflow next to the clock.";
    public const string NoOcrLanguages = "No text-recognition languages are installed. Add one in Windows Settings → Time & language → Language & region.";
    public const string OcrHint = "Text in your captures is read on this PC in this language, so you can search for it.";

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
}
