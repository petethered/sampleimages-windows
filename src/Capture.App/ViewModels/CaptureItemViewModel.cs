using System.Globalization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Store;

namespace Capture.App.ViewModels;

/// <summary>One capture in the flyout: the latest card or an earlier row (BEHAVIOR.md §15).</summary>
public sealed partial class CaptureItemViewModel : ObservableObject
{
    static readonly TimeSpan CopiedFor = TimeSpan.FromSeconds(1.2);

    readonly CaptureRecord record;
    readonly CaptureEngine engine;
    readonly UploadQueue queue;
    readonly TimeProvider time;
    readonly bool signedIn;

    public CaptureItemViewModel(CaptureRecord record, bool signedIn, CaptureEngine engine, UploadQueue queue, TimeProvider time)
    {
        this.record = record; this.signedIn = signedIn; this.engine = engine; this.queue = queue; this.time = time;
    }

    public Guid Id => record.Id;
    public string? ImagePath { get; init; }
    public string? ThumbPath { get; init; }

    /// <summary>The app, or "Screenshot"/"Clipboard" by kind; " · other device" for captures made elsewhere.</summary>
    public string AppLine
    {
        get
        {
            var app = string.IsNullOrWhiteSpace(record.Meta.App) ? (record.Kind == CaptureKind.Screenshot ? "Screenshot" : "Clipboard") : record.Meta.App;
            return record.Source == CaptureSource.Remote ? $"{app} · other device" : app;
        }
    }

    /// <summary>The window title in curly quotes, or null.</summary>
    public string? WindowLine => string.IsNullOrWhiteSpace(record.Meta.Window) ? null : $"“{record.Meta.Window}”";

    public string RelativeTime => Relative(record.CreatedAt, time.GetUtcNow(), time.LocalTimeZone);

    public string StatusText => record.Status switch
    {
        CaptureStatus.Failed => "Failed",
        CaptureStatus.Held => "Waiting",
        var s when s == CaptureStatus.Uploaded => "Uploaded",
        var s when s == CaptureStatus.Queued && !signedIn => "Waiting for sign-in",
        _ => "Uploading",
    };

    public StatusTone Tone => record.Status switch
    {
        CaptureStatus.Failed => StatusTone.Problem,
        CaptureStatus.Held => StatusTone.Busy,
        var s when s == CaptureStatus.Uploaded => StatusTone.Ok,
        _ => StatusTone.Busy,
    };

    /// <summary>Why it failed or waits, shown in red under the capture.</summary>
    public string? FailureText => record.Status switch
    {
        CaptureStatus.Failed f => f.Message,
        CaptureStatus.Held h => h.Message,
        _ => null,
    };

    /// <summary>An earlier row's second line: the reason when there is one (in red), otherwise the status.</summary>
    public string RowStatus => FailureText ?? StatusText;
    public StatusTone RowTone => FailureText is null ? Tone : StatusTone.Problem;

    public bool CanRetry => record.Status is CaptureStatus.Failed;
    public bool LinksEnabled => record.Status == CaptureStatus.Uploaded;

    [ObservableProperty, NotifyPropertyChangedFor(nameof(AiLabel))] public partial bool CopiedAi { get; set; }
    [ObservableProperty] public partial bool CopiedLink { get; set; }
    [ObservableProperty] public partial bool CopiedShare { get; set; }
    [ObservableProperty] public partial bool CopiedImage { get; set; }

    public string AiLabel => CopiedAi ? "Copied" : "Copy for AI paste";

    /// <summary>The full image for the latest card (decoded small enough for 380 px at 2x).</summary>
    public ImageSource? Hero => Load(ImagePath, 760);
    public ImageSource? Thumb => Load(ThumbPath ?? ImagePath, 104);

    [RelayCommand]
    async Task CopyImageAsync() { await engine.CopyImageAsync(Id); await Flash(v => CopiedImage = v); }

    [RelayCommand]
    async Task CopyLinkAsync() { await engine.CopyUrlAsync(Id); if (LinksEnabled) await Flash(v => CopiedLink = v); }

    [RelayCommand]
    async Task CopyShareAsync() { await engine.CopyShareUrlAsync(Id); if (LinksEnabled) await Flash(v => CopiedShare = v); }

    [RelayCommand]
    async Task CopyAiPasteAsync() { await engine.CopyAiPasteAsync(Id); if (LinksEnabled) await Flash(v => CopiedAi = v); }

    [RelayCommand]
    Task RetryAsync() => queue.RetryAsync(Id);

    /// <summary>Shows the check mark for 1.2 s.</summary>
    async Task Flash(Action<bool> set)
    {
        set(true);
        _ = Task.Delay(CopiedFor, time).ContinueWith(_ => set(false), TaskScheduler.Default);
        await Task.CompletedTask;
    }

    /// <summary>"now", "2 min. ago", "3 hr. ago", "yesterday", "4 days ago", then the date.</summary>
    public static string Relative(DateTimeOffset at, DateTimeOffset now, TimeZoneInfo zone)
    {
        var ago = now - at;
        if (ago < TimeSpan.FromMinutes(1)) return "now";
        if (ago < TimeSpan.FromHours(1)) return $"{(int)ago.TotalMinutes} min. ago";
        var day = TimeZoneInfo.ConvertTime(at, zone).Date;
        var today = TimeZoneInfo.ConvertTime(now, zone).Date;
        if (ago < TimeSpan.FromHours(24) && day == today) return $"{(int)ago.TotalHours} hr. ago";
        var days = (today - day).Days;
        if (days <= 1) return "yesterday";
        if (days < 7) return $"{days} days ago";
        return TimeZoneInfo.ConvertTime(at, zone).ToString("MMM d", CultureInfo.InvariantCulture);
    }

    static ImageSource? Load(string? path, int decodeWidth)
    {
        if (path is null || !File.Exists(path)) return null;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.DecodePixelWidth = decodeWidth;
            image.UriSource = new Uri(path);
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or InvalidOperationException or ArgumentException)
        {
            return null;
        }
    }
}

public enum StatusTone { Ok, Busy, Problem }
