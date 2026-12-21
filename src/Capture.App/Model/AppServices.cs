using Capture.App.Platform;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Auth;
using Capture.Core.Hotkey;
using Capture.Core.Inputs;
using Capture.Core.Realtime;
using Capture.Core.Settings;
using Capture.Core.Store;
using Capture.Core.Updates;

namespace Capture.App;

/// <summary>
/// Everything <see cref="AppModel"/> is built from, in three groups. The app builds the real ones
/// (App.xaml.cs); tests build them from fakes (TestServices). Every member is required; the four that
/// can be missing are nullable, and a caller passes null for them on purpose.
/// </summary>
public sealed record AppServices(AppServices.CoreServices Core, AppServices.InputServices Inputs, AppServices.BackgroundServices Background)
{
    /// <summary>The account, the captures and the upload loop.</summary>
    public sealed record CoreServices(AppSettings Settings, ITokenStore Tokens, ICaptureApi Api, LocalStore Store, UploadQueue Queue,
        CaptureEngine Engine, IRemoteImageFetcher Fetcher, TimeProvider Time);

    /// <summary>Where captures come from. No hotkey or no Snipping Tool launcher means the shortcut does nothing.</summary>
    public sealed record InputServices(IClipboardSource Clipboard, IScreenshotFolder Folder, IContextReader Context,
        IGlobalHotkey? Hotkey, ISnipLauncher? Snips);

    /// <summary>
    /// Work that runs on its own. No realtime client means live updates stay off; no update source
    /// means a dev build's (<see cref="DevBuildUpdates"/>).
    /// </summary>
    public sealed record BackgroundServices(RealtimeClient? Realtime, IUpdateSource? Updates);
}
