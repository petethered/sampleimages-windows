using Capture.App.Platform;
using Capture.Core.Hotkey;
using Capture.Core.Inputs;
using Capture.Core.Realtime;
using Capture.Core.Tests;
using Capture.Core.Updates;

namespace Capture.App.Tests;

internal static class TestServices
{
    /// <summary>
    /// The services an <see cref="AppHarness"/> model is built from: its store, queue, engine and fakes,
    /// with today's defaults in one place. Named arguments override each optional piece.
    /// </summary>
    public static AppServices Build(AppHarness h, IContextReader? context = null, RealtimeClient? realtime = null,
        IGlobalHotkey? hotkey = null, ISnipLauncher? snips = null, IUpdateSource? updates = null) =>
        new(new AppServices.CoreServices(h.Settings, h.Tokens, h.Api, h.Store, h.Queue, h.Engine, new RemoteImageFetcher(), h.Time),
            new AppServices.InputServices(h.Clipboard, h.Folder, context ?? new FixedContext(null), hotkey, snips),
            new AppServices.BackgroundServices(realtime, updates));
}
