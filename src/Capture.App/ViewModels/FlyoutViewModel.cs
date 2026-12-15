using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Capture.Core;
using Capture.Core.Settings;
using Capture.Core.Store;

namespace Capture.App.ViewModels;

/// <summary>One notice at the top of the flyout, with an optional button.</summary>
public sealed record Notice(string Text, string? ActionLabel = null, Action? Action = null);

/// <summary>The tray flyout (BEHAVIOR.md §15, DESIGN.md): latest capture large, earlier ones as rows, search, footer.</summary>
public sealed partial class FlyoutViewModel : ObservableObject
{
    readonly AppModel model;
    readonly UploadQueue queue;
    readonly TimeProvider time;
    readonly Action openSettings;
    readonly Action quit;
    readonly Action<string> openUrl;

    public FlyoutViewModel(AppModel model, UploadQueue queue, TimeProvider time, Action openSettings, Action quit, Action<string> openUrl)
    {
        this.model = model; this.queue = queue; this.time = time;
        this.openSettings = openSettings; this.quit = quit; this.openUrl = openUrl;
        model.PropertyChanged += OnModelChanged;
        model.Engine.RecordsChanged += () => model.Post(Refresh);
        model.Updates.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(UpdateChecker.AvailableVersion)) Refresh(); };
        Refresh();
    }

    [ObservableProperty] public partial string Query { get; set; } = "";
    [ObservableProperty] public partial CaptureItemViewModel? Latest { get; private set; }
    [ObservableProperty] public partial IReadOnlyList<CaptureItemViewModel> Rows { get; private set; } = [];
    [ObservableProperty] public partial Notice? Notice { get; private set; }
    [ObservableProperty] public partial string? EmptyText { get; private set; }
    [ObservableProperty] public partial bool ShowEarlierLabel { get; private set; }

    public string PauseLabel => model.Paused ? "Resume capture" : "Pause capture";

    partial void OnQueryChanged(string value) => Refresh();

    /// <summary>Rebuilds everything from the store; called when records or the account change.</summary>
    public void Refresh()
    {
        var searching = !string.IsNullOrWhiteSpace(Query);
        var records = model.Engine.Search(Query);
        var items = records.Select(Item).ToList();
        Latest = searching ? null : items.FirstOrDefault();
        Rows = searching ? items : [.. items.Skip(1)];
        ShowEarlierLabel = !searching && Rows.Count > 0;
        EmptyText = items.Count > 0 ? null : searching ? "No captures match." : "Nothing captured yet. Take a screenshot or copy an image.";
        Notice = NoticeNow();
        OnPropertyChanged(nameof(PauseLabel));
    }

    CaptureItemViewModel Item(CaptureRecord r) => new(r, model.SignedIn, model.Engine, queue, time)
    {
        ImagePath = model.Store.ImagePath(r),
        ThumbPath = model.Store.ThumbPath(r),
    };

    /// <summary>The Mac's order (MenuView): sign in, a held capture, an update, then a taken shortcut.</summary>
    Notice? NoticeNow()
    {
        if (!model.SignedIn) return new Notice("Sign in to upload: captures are queued.", "Sign in…", openSettings);
        var held = model.Engine.Records.Select(r => r.Status).OfType<CaptureStatus.Held>().FirstOrDefault();
        if (held is not null) return new Notice($"{held.Message}. The link in your inbox finishes it.");
        if (model.Updates.AvailableVersion is { } version)
            return new Notice($"SampleImages {version} is available.", "Install…", () => _ = model.Updates.InstallAsync());
        if (model.HotkeyNotice is { } taken) return new Notice(taken, "Settings…", () =>
        {
            model.Settings.SettingsTab = SettingsTab.Shortcut;
            openSettings();
        });
        return null;
    }

    void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppModel.SignedIn) or nameof(AppModel.TrayState) or nameof(AppModel.Paused) or nameof(AppModel.HotkeyNotice)) Refresh();
    }

    /// <summary>Images dropped on the flyout: uploaded, then their links copied together.</summary>
    public Task DropAsync(IReadOnlyList<Capture.Core.Inputs.DropEntry> entries) => model.IngestDropAsync(entries);

    [RelayCommand]
    void OpenWebApp() => openUrl(AppSettings.WebBase.ToString());

    [RelayCommand]
    void TogglePause()
    {
        model.Paused = !model.Paused;
        OnPropertyChanged(nameof(PauseLabel));
    }

    [RelayCommand]
    void OpenSettings() => openSettings();

    [RelayCommand]
    void Quit() => quit();
}
