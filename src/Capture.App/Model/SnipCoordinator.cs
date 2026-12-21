using Capture.App.Platform;
using Capture.Core;
using Capture.Core.Hotkey;
using Capture.Core.Inputs;
using Capture.Core.Settings;

namespace Capture.App;

/// <summary>
/// The shortcut (BEHAVIOR.md §2.3): registers it, and when it's pressed opens Snipping Tool and treats the
/// next copied snip within a minute as a hotkey capture, even while capture is paused.
/// </summary>
internal sealed class SnipCoordinator
{
    readonly IAppModelState model;
    readonly AppSettings settings;
    readonly IClipboardSource clipboard;
    readonly IContextReader context;
    readonly IGlobalHotkey? hotkey;
    readonly ISnipLauncher? snips;
    readonly CaptureEngine engine;
    readonly TimeProvider time;
    readonly SnipSession snip;
    /// <summary>Pauses the clipboard again if a snip is cancelled while capture is paused.</summary>
    ITimer? snipExpiry;

    public SnipCoordinator(IAppModelState model, AppSettings settings, IClipboardSource clipboard, IContextReader context,
        IGlobalHotkey? hotkey, ISnipLauncher? snips, CaptureEngine engine, TimeProvider time)
    {
        this.model = model; this.settings = settings; this.clipboard = clipboard; this.context = context;
        this.hotkey = hotkey; this.snips = snips; this.engine = engine; this.time = time;
        snip = new SnipSession(time);
        if (hotkey is not null) hotkey.Pressed += OnHotkeyPressed;
    }

    /// <summary>The app in front when the hotkey was pressed: the snip's context, not Snipping Tool's.</summary>
    public FrontApp? SnipFront { get; private set; }

    /// <summary>A snip is expected: the clipboard is watched even while paused.</summary>
    public bool Armed => snip.Armed;

    /// <summary>Whether this copy is the expected snip; ends the session if so.</summary>
    public bool TryClaim() => snip.TryClaim();

    public static string TakenNotice(KeyCombo combo) => $"{combo.Display} is taken by another app. Choose another shortcut in Settings.";

    /// <summary>
    /// Opens Snipping Tool; the next copied image within a minute is the snip, captured with source
    /// Hotkey (its link is copied once uploaded), even while capture is paused.
    /// </summary>
    void OnHotkeyPressed()
    {
        SnipFront = context.Frontmost();
        snip.Arm();
        clipboard.Paused = false;
        snipExpiry?.Dispose();
        snipExpiry = time.CreateTimer(_ => model.Post(() => { if (!snip.Armed) clipboard.Paused = model.Paused; }),
            null, SnipSession.Window + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        if (snips?.Launch() == true) return;
        snip.Cancel();
        clipboard.Paused = model.Paused;
        engine.Announce(HudMessages.SnippingToolFailed);
    }

    /// <summary>Sets the shortcut (null turns it off). Returns an error and keeps the old one when another app holds it.</summary>
    public string? SetHotkey(KeyCombo? combo)
    {
        if (combo is not { } wanted)
        {
            hotkey?.Unregister();
            settings.Hotkey = null;
            model.HotkeyNotice = null;
            return null;
        }
        if (hotkey is null || hotkey.Register(wanted))
        {
            settings.Hotkey = wanted;
            model.HotkeyNotice = null;
            return null;
        }
        ResumeHotkey();
        return TakenNotice(wanted);
    }

    /// <summary>While the recorder listens, so pressing the current shortcut records it rather than firing it.</summary>
    public void SuspendHotkey() => hotkey?.Unregister();

    /// <summary>Registers the saved shortcut again; a failure shows the flyout notice.</summary>
    public void ResumeHotkey()
    {
        if (hotkey is null) return;
        if (settings.Hotkey is not { } combo)
        {
            model.HotkeyNotice = null;
            return;
        }
        model.HotkeyNotice = hotkey.Register(combo) ? null : TakenNotice(combo);
    }

    /// <summary>Quitting: the shortcut is released and a pending snip expiry is dropped.</summary>
    public void Stop()
    {
        hotkey?.Unregister();
        snipExpiry?.Dispose();
    }
}
