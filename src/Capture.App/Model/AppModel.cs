using CommunityToolkit.Mvvm.ComponentModel;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Auth;
using Capture.Core.Hotkey;
using Capture.App.Platform;
using Capture.Core.Inputs;
using Capture.Core.Settings;
using Capture.Core.Store;

namespace Capture.App;

/// <summary>What the tray icon shows, first match wins (BEHAVIOR.md §15).</summary>
public enum TrayState { Idle, Uploading, Warning, Paused }

/// <summary>
/// The app's state, which the views bind to, and its wiring: the capture sources feeding the engine,
/// the upload loop, and waking from sleep (BEHAVIOR.md §11–12). The account, live updates and the
/// shortcut are done by <see cref="AccountSession"/>, <see cref="RealtimeRunner"/> and
/// <see cref="SnipCoordinator"/>, behind the members here.
/// </summary>
public sealed partial class AppModel : ObservableObject, IAppModelState
{
    public const string TokenSaveFailed = AccountSession.TokenSaveFailed;

    readonly AppSettings settings;
    readonly ITokenStore tokens;
    readonly LocalStore store;
    readonly UploadQueue queue;
    readonly CaptureEngine engine;
    readonly IClipboardSource clipboard;
    readonly IScreenshotFolder folder;
    readonly IContextReader context;
    readonly IRemoteImageFetcher fetcher;
    readonly Action<Action> post;
    readonly AccountSession account;
    readonly RealtimeRunner realtime;
    readonly SnipCoordinator snipper;
    CancellationTokenSource? running;
    Task? loop;

    /// <param name="post">Runs a state change on the UI thread (tests run it inline).</param>
    public AppModel(AppServices services, Action<Action> post)
    {
        var (core, inputs, background) = (services.Core, services.Inputs, services.Background);
        settings = core.Settings; tokens = core.Tokens; store = core.Store; queue = core.Queue; engine = core.Engine;
        fetcher = core.Fetcher;
        clipboard = inputs.Clipboard; folder = inputs.Folder; context = inputs.Context;
        this.post = post;
        snipper = new SnipCoordinator(this, settings, clipboard, context, inputs.Hotkey, inputs.Snips, engine, core.Time);
        realtime = new RealtimeRunner(this, background.Realtime, engine, tokens, LoadAccountAsync);
        account = new AccountSession(this, tokens, core.Api, queue, engine, realtime);
        SignedIn = tokens.Read() is not null;
        engine.SignedIn = SignedIn;
        Paused = settings.Paused;
        clipboard.Paused = settings.Paused;
        TrayState = ComputeTrayState(Paused, SignedIn, store.Records);
        engine.RecordsChanged += () => this.post(() => TrayState = ComputeTrayState(Paused, SignedIn, store.Records));
        Updates = new UpdateChecker(background.Updates ?? new DevBuildUpdates(), settings, engine.Announce, core.Time, this.post);
    }

    /// <summary>Daily update checks and Install… (Settings → General, the flyout notice).</summary>
    public UpdateChecker Updates { get; }

    public CaptureEngine Engine => engine;
    public AppSettings Settings => settings;
    public LocalStore Store => store;
    public UploadQueue Queue => queue;

    /// <summary>Runs an action on the UI thread.</summary>
    public void Post(Action action) => post(action);
    public IScreenshotFolder Folder => folder;

    /// <summary>Null while signed out. An empty email means signed in but not yet confirmed (offline launch).</summary>
    [ObservableProperty] public partial Account? Account { get; set; }
    [ObservableProperty] public partial bool SignedIn { get; set; }
    [ObservableProperty] public partial bool SignInBusy { get; set; }
    [ObservableProperty] public partial string? SignInError { get; set; }
    [ObservableProperty] public partial TrayState TrayState { get; set; }
    /// <summary>Live updates are connected (BEHAVIOR.md §13: shown in Settings while it runs).</summary>
    [ObservableProperty] public partial bool Live { get; set; }
    /// <summary>The shortcut couldn't be registered: the flyout says so, with "Settings…".</summary>
    [ObservableProperty] public partial string? HotkeyNotice { get; set; }

    /// <summary>Stops the clipboard and folder from capturing. The hotkey still works.</summary>
    public bool Paused
    {
        get;
        set
        {
            if (!SetProperty(ref field, value)) return;
            settings.Paused = value;
            clipboard.Paused = value && !snipper.Armed;
            TrayState = ComputeTrayState(value, SignedIn, store.Records);
        }
    }

    /// <summary>Starts the capture sources, the upload loop and the account check.</summary>
    public void Start()
    {
        if (running is not null) return;
        running = new CancellationTokenSource();
        clipboard.ImageCopied += OnImageCopied;
        folder.FileAppeared += OnFileAppeared;
        folder.Apply(settings.FolderWatch);
        ResumeHotkey();
        Updates.Start();
        // Off the UI thread: uploads read files and save the store, and quitting must not wait on the UI.
        var token = running.Token;
        loop = Task.Run(() => queue.RunAsync(async r =>
        {
            await engine.RecordDidChangeAsync(r);
            await account.AfterRecordChangeAsync(r);
        }, token));
        if (SignedIn)
        {
            _ = LoadAccountAsync();
            realtime.Start();
        }
    }

    public async Task StopAsync()
    {
        if (running is null) return;
        clipboard.ImageCopied -= OnImageCopied;
        folder.FileAppeared -= OnFileAppeared;
        snipper.Stop();
        Updates.Stop();
        // Cancel both loops before waiting on either: quitting has only a couple of seconds.
        var realtimeStopped = realtime.StopAsync();
        await running.CancelAsync().ConfigureAwait(false);
        if (loop is not null) await loop.ConfigureAwait(false);
        await realtimeStopped.ConfigureAwait(false);
        running = null;
    }

    void OnImageCopied(CopiedImage image)
    {
        // Only Snipping Tool's copy ends the session: after Esc, a browser's "Copy image" is ordinary.
        var fromHotkey = image.MarkedScreenshot && snipper.TryClaim();
        if (!snipper.Armed) clipboard.Paused = Paused;
        if (!fromHotkey && Paused) return;
        var app = fromHotkey ? snipper.SnipFront : image.App;
        _ = Task.Run(() => IngestAsync(image.Data, fromHotkey ? CaptureSource.Hotkey : CaptureSource.Clipboard, app, null, image.MarkedScreenshot));
    }

    /// <summary>Ingests off the UI thread, and logs a failure rather than losing it in a forgotten task.</summary>
    async Task IngestAsync(byte[] data, CaptureSource source, FrontApp? app, string? filename, bool marked = false)
    {
        try { await engine.IngestAsync(data, source, app, filename, marked); }
        catch (Exception e) { Log.Error("capture failed: {E}", e); }
    }

    void OnFileAppeared(string path)
    {
        if (Paused) return;
        var front = context.Frontmost();
        _ = Task.Run(async () =>
        {
            byte[] data;
            try
            {
                // Read only, and let others keep writing or deleting it.
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                if (stream.Length > ClipboardListener.MaxFileBytes)
                {
                    Log.Warn("Screenshots folder file skipped, too large ({N} bytes)", stream.Length);
                    return;
                }
                data = new byte[stream.Length];
                await stream.ReadExactlyAsync(data);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Log.Warn("Screenshots folder file unreadable: {E}", e);
                return;
            }
            await IngestAsync(data, CaptureSource.Folder, front, Path.GetFileName(path));
        });
    }

    // --- Drops onto the flyout (BEHAVIOR.md §14) -------------------------------------------------

    /// <summary>What was dropped on the flyout: read, downloaded and ingested off the UI thread; links copied together once uploaded.</summary>
    public Task IngestDropAsync(IReadOnlyList<DropEntry> entries) => IngestEntriesAsync(entries, context.Frontmost());

    /// <summary>
    /// Images from the Share window (already copied into <paramref name="inbox"/>): uploaded like a drop, with no
    /// context (the app in front is the share window), then their copies deleted. Paths already being ingested
    /// are skipped: a second launch can find a share in the inbox while its pipe delivery is still uploading.
    /// Returns how many paths it took.
    /// </summary>
    public async Task<int> IngestSharedAsync(IReadOnlyList<string> paths, string inbox)
    {
        List<string> taken;
        // File.Exists: a delivery that finished between the caller's Pending() and here has deleted its files.
        lock (sharesInFlight) taken = [.. paths.Where(p => File.Exists(p) && sharesInFlight.Add(p))];
        if (taken.Count == 0) return 0;
        try
        {
            // Kept when the ingest failed: the start-up pass over the inbox tries them again.
            if (await IngestEntriesAsync([.. taken.Select(p => new DropEntry.File(p))], front: null))
                ShareInbox.Remove(inbox, taken);
        }
        finally
        {
            lock (sharesInFlight) sharesInFlight.ExceptWith(taken);
        }
        return taken.Count;
    }
    /// <summary>Share paths being ingested now.</summary>
    readonly HashSet<string> sharesInFlight = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>False when the ingest itself failed (the HUD says so).</summary>
    Task<bool> IngestEntriesAsync(IReadOnlyList<DropEntry> entries, FrontApp? front) =>
        Task.Run(async () =>
        {
            try
            {
                // Bitmaps are converted here rather than during the drop, which runs on the UI thread.
                var ready = entries.Select(e => e is DropEntry.Bitmap b && WicImageNormalizer.DibToPng(b.Dib) is { Length: > 0 } png
                    ? new DropEntry.ImageData(png, b.SourceUrl) : e).ToList();
                var (items, skipped) = DropReader.Items(ready);
                var (images, moreSkipped, failed) = await DropLoader.LoadAsync(items, fetcher);
                await engine.IngestDroppedAsync(images, skipped + moreSkipped, failed, front);
                return true;
            }
            catch (Exception e)
            {
                Log.Error("drop failed: {E}", e);
                engine.Announce(HudMessages.DropFailed);
                return false;
            }
        });

    /// <summary>
    /// Starts <paramref name="work"/> on the caller's thread (its synchronous part runs now, in order) without
    /// waiting for the rest, and logs anything it throws instead of losing it.
    /// </summary>
    public static void Fire(Func<Task> work, string what)
    {
        Task task;
        try { task = work(); }
        catch (Exception e) { Log.Error("{W} failed: {E}", Log.Public(what), e); return; }
        _ = task.ContinueWith(t => Log.Error("{W} failed: {E}", Log.Public(what), t.Exception!.GetBaseException()),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
    }

    // --- Shortcut (SnipCoordinator, BEHAVIOR.md §2.3) -------------------------------------------

    public static string TakenNotice(KeyCombo combo) => SnipCoordinator.TakenNotice(combo);

    /// <summary>Sets the shortcut (null turns it off). Returns an error and keeps the old one when another app holds it.</summary>
    public string? SetHotkey(KeyCombo? combo) => snipper.SetHotkey(combo);

    /// <summary>While the recorder listens (see <see cref="SnipCoordinator"/>).</summary>
    public void SuspendHotkey() => snipper.SuspendHotkey();
    public void ResumeHotkey() => snipper.ResumeHotkey();

    // --- Account (AccountSession, BEHAVIOR.md §11) ----------------------------------------------

    /// <summary>Signs in and stores the device token. False on failure, with <see cref="SignInError"/> set.</summary>
    public Task<bool> SignInAsync(string email, string password, string deviceName) => account.SignInAsync(email, password, deviceName);

    /// <summary>Forgets the token here; no API call. Captures stay, and queued ones wait for the next sign-in.</summary>
    public void SignOut() => account.SignOut();

    /// <summary>Reads /me: a 401 signs out; offline keeps what's known ("Signed in (offline)").</summary>
    public Task LoadAccountAsync() => account.LoadAccountAsync();
    public Task SignOutIfTokenRevokedAsync() => account.SignOutIfTokenRevokedAsync();

    /// <summary>Waking from sleep: retry uploads now, and refresh a stale account.</summary>
    public async Task OnResumeAsync()
    {
        folder.Apply(settings.FolderWatch);
        queue.Kick();
        await account.RefreshAccountIfStaleAsync();
    }

    public static string SignInMessage(ApiException e) => AccountSession.SignInMessage(e);

    public static TrayState ComputeTrayState(bool paused, bool signedIn, IReadOnlyList<CaptureRecord> records)
    {
        if (paused) return TrayState.Paused;
        if (!signedIn || records.Any(r => r.Status is CaptureStatus.Failed or CaptureStatus.Held)) return TrayState.Warning;
        if (records.Any(r => r.Status == CaptureStatus.Queued || r.Status == CaptureStatus.Uploading)) return TrayState.Uploading;
        return TrayState.Idle;
    }

    // --- What the pieces share (IAppModelState) --------------------------------------------------
    bool IAppModelState.Running => running is not null;

    void IAppModelState.SetSignedIn(bool value)
    {
        SignedIn = value;
        engine.SignedIn = value;
        TrayState = ComputeTrayState(Paused, value, store.Records);
    }
}
