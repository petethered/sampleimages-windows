using Capture.App;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Auth;
using Capture.Core.Inputs;
using Capture.Core.Realtime;
using Capture.Core.Settings;
using Capture.Core.Store;
using Capture.Core.Tests;
using Microsoft.Extensions.Time.Testing;

namespace Capture.App.Tests;
/// <summary>An AppModel over fakes, with a real store, queue and engine.</summary>
public sealed class AppHarness : IDisposable
{
    public readonly string Root = Fixtures.TempDir();
    public readonly FakeTimeProvider Time = new(DateTimeOffset.FromUnixTimeSeconds(1_797_000_000));
    public readonly FakeApi Api;
    public readonly MemoryTokenStore Tokens;
    public readonly FakeClipboardSource Clipboard = new();
    public readonly FakeFolder Folder = new();
    public readonly AppSettings Settings;
    public readonly List<string> Hud = [];
    public LocalStore Store = null!;
    public UploadQueue Queue = null!;
    public CaptureEngine Engine = null!;
    public AppModel Model = null!;

    AppHarness(FakeApi api, string? token)
    {
        Api = api;
        Tokens = new MemoryTokenStore(token);
        Settings = AppSettings.Load(Path.Combine(Root, "settings.json"));
    }

    public static async Task<AppHarness> CreateAsync(FakeApi? api = null, string? token = null, ISseTransport? transport = null,
        FakeHotkey? hotkey = null, FakeSnipLauncher? snips = null, IContextReader? context = null, Capture.Core.Updates.IUpdateSource? updates = null)
    {
        var h = new AppHarness(api ?? new FakeApi(), token);
        h.Store = await LocalStore.OpenAsync(Path.Combine(h.Root, "store"));
        h.Queue = new UploadQueue(h.Store, h.Api, h.Time, (_, _) => Task.CompletedTask);
        h.Engine = new CaptureEngine(h.Settings, h.Store, h.Queue, h.Api, new FakeNormalizer(), new FakeAnalyzer(), new FixedContext(null),
            new FakeWriter(), h.Time);
        h.Engine.HudRequested += m => { lock (h.Hud) h.Hud.Add(m); };
        // Backoff waits forever (until cancelled), so a test sees one connection at a time.
        var realtime = transport is null ? null : new RealtimeClient(h.Api, transport, h.Time, (_, ct) => Task.Delay(Timeout.Infinite, ct));
        h.Model = new AppModel(TestServices.Build(h, context: context, realtime: realtime, hotkey: hotkey, snips: snips, updates: updates), a => a());
        return h;
    }

    public void Dispose() => TempFolder.Remove(Root);

    /// <summary>Waits up to 2 s for <paramref name="condition"/>; returns whether it came true.</summary>
    public static async Task<bool> Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++) await Task.Delay(20);
        return condition();
    }
}
