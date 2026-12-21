using Capture.Core.Api;
using Capture.Core.Inputs;
using Capture.Core.Settings;
using Capture.Core.Store;
using Microsoft.Extensions.Time.Testing;

namespace Capture.Core.Tests;
/// <summary>An engine wired to fakes: temp store, scripted API, fake clipboard, settable clock.</summary>
public sealed class EngineHarness : IDisposable
{
    public readonly string Root = Fixtures.TempDir();
    public readonly FakeTimeProvider Time = new(DateTimeOffset.FromUnixTimeSeconds(1_797_000_000));
    public readonly FakeApi Api;
    public readonly FakeWriter Writer = new();
    public readonly AppSettings Settings;
    public LocalStore Store = null!;
    public UploadQueue Queue = null!;
    public CaptureEngine Engine = null!;
    public readonly List<string> Hud = [];

    public static readonly FrontApp Terminal = new("WindowsTerminal", "Terminal", null);
    public static readonly byte[] Png = FixtureImages.Image("seed4");

    EngineHarness(FakeApi api)
    {
        Api = api;
        Settings = AppSettings.Load(Path.Combine(Root, "settings.json"));
    }

    public static async Task<EngineHarness> CreateAsync(FakeApi? api = null)
    {
        var h = new EngineHarness(api ?? new FakeApi());
        h.Store = await LocalStore.OpenAsync(Path.Combine(h.Root, "store"));
        h.Queue = new UploadQueue(h.Store, h.Api, h.Time, (_, _) => Task.CompletedTask);
        h.Engine = h.NewEngine(settle: _ => Task.CompletedTask);
        h.Engine.HudRequested += m => { lock (h.Hud) h.Hud.Add(m); };
        return h;
    }

    /// <summary>An engine over this harness's store, queue and fakes.</summary>
    public CaptureEngine NewEngine(Func<TimeSpan, Task>? settle = null) =>
        new(Settings, Store, Queue, Api, new FakeNormalizer(), new FakeAnalyzer(), new FakeContext(), Writer, Time, settle);

    public string? LastHud { get { lock (Hud) return Hud.LastOrDefault(); } }
    public Task UploadAsync() => Queue.DrainAsync(Engine.RecordDidChangeAsync);
    public void Advance(double seconds) => Time.Advance(TimeSpan.FromSeconds(seconds));

    /// <summary>Puts an uploaded record in the store whose links were fetched <paramref name="age"/> ago.</summary>
    public async Task<CaptureRecord> UploadedRecordAsync(TimeSpan age, RemoteCapture remote)
    {
        var r = Fixtures.Record(createdAt: Time.GetUtcNow(), status: CaptureStatus.Uploaded) with
        {
            Remote = remote,
            RemoteFetchedAt = Time.GetUtcNow() - age,
        };
        await Store.AddAsync(r, Png, []);
        return r;
    }

    public void Dispose() => TempFolder.Remove(Root);
}
