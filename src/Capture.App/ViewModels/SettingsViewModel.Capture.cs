using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.Input;
using Capture.Core.Settings;

namespace Capture.App.ViewModels;

/// <summary>The Capture tab: capturing on or off, the Screenshots folder, excluded apps and browser addresses.</summary>
public sealed partial class SettingsViewModel
{
    public const string AlwaysSkippedHint = "Password managers are always skipped.";
    public const string NoAppsHint = "No apps. Password managers are always skipped.";
    public const string BrowserHint = "Works with Edge, Chrome, Firefox and most other browsers. Turn this off to keep only the app and window title.";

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
}
