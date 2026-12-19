using CommunityToolkit.Mvvm.ComponentModel;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Auth;
using Capture.Core.Hotkey;
using Capture.App.Platform;
using Capture.Core.Inputs;
using Capture.Core.Realtime;
using Capture.Core.Settings;
using Capture.Core.Store;
using Capture.Core.Updates;

namespace Capture.App;

/// <summary>What the tray icon shows, first match wins (BEHAVIOR.md §15).</summary>
public enum TrayState { Idle, Uploading, Warning, Paused }

/// <summary>
/// The app's state and wiring: the account (sign in, sign out, a revoked token), the capture
/// sources feeding the engine, the upload loop, and waking from sleep (BEHAVIOR.md §11–12).
/// </summary>
public sealed partial class AppModel : ObservableObject
{
    public const string TokenSaveFailed = "Couldn't save the sign-in to Credential Manager.";

    readonly AppSettings settings;
    readonly ITokenStore tokens;
    readonly ICaptureApi api;
    readonly LocalStore store;
    readonly UploadQueue queue;
    readonly CaptureEngine engine;
    readonly IClipboardSource clipboard;
    readonly IScreenshotFolder folder;
    readonly IContextReader context;
    readonly Action<Action> post;
    readonly RealtimeClient? realtime;
    readonly IGlobalHotkey? hotkey;
    readonly ISnipLauncher? snips;
    readonly SnipSession snip;
    readonly TimeProvider time;
    readonly IRemoteImageFetcher fetcher;
    /// <summary>The app in front when the hotkey was pressed: the snip's context, not Snipping Tool's.</summary>
    FrontApp? snipFront;
    /// <summary>Pauses the clipboard again if a snip is cancelled while capture is paused.</summary>
    ITimer? snipExpiry;
    readonly Lock realtimeGate = new();
    CancellationTokenSource? running;
    Task? loop;
    CancellationTokenSource? realtimeRun;
    Task? realtimeLoop;

    /// <param name="post">Runs a state change on the UI thread (tests run it inline).</param>
    /// <param name="realtime">Live updates from other devices; none when null.</param>
    public AppModel(AppSettings settings, ITokenStore tokens, ICaptureApi api, LocalStore store, UploadQueue queue, CaptureEngine engine,
        IClipboardSource clipboard, IScreenshotFolder folder, IContextReader context, Action<Action>? post = null, RealtimeClient? realtime = null,
        IGlobalHotkey? hotkey = null, ISnipLauncher? snips = null, TimeProvider? time = null, IRemoteImageFetcher? fetcher = null,
        IUpdateSource? updates = null)
    {
        this.fetcher = fetcher ?? new RemoteImageFetcher();
        this.realtime = realtime;
        this.hotkey = hotkey;
        this.snips = snips;
        this.time = time ?? TimeProvider.System;
        snip = new SnipSession(this.time);
        if (hotkey is not null) hotkey.Pressed += OnHotkeyPressed;
        this.settings = settings; this.tokens = tokens; this.api = api; this.store = store; this.queue = queue;
        this.engine = engine; this.clipboard = clipboard; this.folder = folder; this.context = context;
        this.post = post ?? (a => a());
        SignedIn = tokens.Read() is not null;
        engine.SignedIn = SignedIn;
        Paused = settings.Paused;
        clipboard.Paused = settings.Paused;
        TrayState = ComputeTrayState(Paused, SignedIn, store.Records);
        engine.RecordsChanged += () => this.post(() => TrayState = ComputeTrayState(Paused, SignedIn, store.Records));
        Updates = new UpdateChecker(updates ?? new DevBuildUpdates(), settings, engine.Announce, this.time, this.post);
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
            clipboard.Paused = value && !snip.Armed;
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
            await AfterRecordChangeAsync(r);
        }, token));
        if (SignedIn)
        {
            _ = LoadAccountAsync();
            StartRealtime();
        }
    }

    public async Task StopAsync()
    {
        if (running is null) return;
        clipboard.ImageCopied -= OnImageCopied;
        folder.FileAppeared -= OnFileAppeared;
        hotkey?.Unregister();
        snipExpiry?.Dispose();
        Updates.Stop();
        // Cancel both loops before waiting on either: quitting has only a couple of seconds.
        var realtimeStopped = StopRealtimeAsync();
        await running.CancelAsync().ConfigureAwait(false);
        if (loop is not null) await loop.ConfigureAwait(false);
        await realtimeStopped.ConfigureAwait(false);
        running = null;
    }

    void OnImageCopied(CopiedImage image)
    {
        // Only Snipping Tool's copy ends the session: after Esc, a browser's "Copy image" is ordinary.
        var fromHotkey = image.MarkedScreenshot && snip.TryClaim();
        if (!snip.Armed) clipboard.Paused = Paused;
        if (!fromHotkey && Paused) return;
        var app = fromHotkey ? snipFront : image.App;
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

    // --- Live updates (BEHAVIOR.md §13) -------------------------------------------------------

    /// <summary>Connects to the account's channel while signed in; every connect catches up.</summary>
    void StartRealtime()
    {
        if (realtime is null) return;
        lock (realtimeGate)
        {
            if (realtimeRun is not null) return;
            var cts = realtimeRun = new CancellationTokenSource();
            realtimeLoop = Task.Run(async () =>
            {
                try
                {
                    await realtime.RunAsync(e => engine.ApplyAsync(e), async _ =>
                    {
                        SetLive(cts, true);
                        await engine.CatchUpAsync();
                    }, cts.Token);
                }
                catch (Exception e) { Log.Error("live updates stopped: {E}", e); }
                SetLive(cts, false);
                var stoppedByItself = false;
                lock (realtimeGate)
                {
                    if (realtimeRun == cts)
                    {
                        realtimeRun = null;
                        stoppedByItself = true;
                    }
                }
                if (stoppedByItself) cts.Dispose();
                // Stopped by itself: a 401 for the token. Ask the server before signing out.
                if (stoppedByItself && tokens.Read() is not null)
                {
                    try { await LoadAccountAsync(); }
                    catch (Exception e) { Log.Error("account check after live updates stopped: {E}", e); }
                }
            });
        }
    }

    /// <summary>Only the current run may change <see cref="Live"/>: an old one ending after a quick sign-out and sign-in mustn't turn it off.</summary>
    void SetLive(CancellationTokenSource run, bool live) => post(() =>
    {
        CancellationTokenSource? now;
        lock (realtimeGate) now = realtimeRun;
        if (live) { if (now == run) Live = true; }
        else if (now == run || now is null) Live = false;
    });

    async Task StopRealtimeAsync()
    {
        CancellationTokenSource? cts;
        Task? loop;
        lock (realtimeGate)
        {
            cts = realtimeRun;
            loop = realtimeLoop;
            realtimeRun = null;
        }
        if (cts is null) return;
        await cts.CancelAsync().ConfigureAwait(false);
        if (loop is not null) await loop.ConfigureAwait(false);
        cts.Dispose();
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

    // --- Hotkey (BEHAVIOR.md §2.3) -----------------------------------------------------------

    public static string TakenNotice(KeyCombo combo) => $"{combo.Display} is taken by another app. Choose another shortcut in Settings.";

    /// <summary>
    /// Opens Snipping Tool; the next copied image within a minute is the snip, captured with source
    /// Hotkey (its link is copied once uploaded), even while capture is paused.
    /// </summary>
    void OnHotkeyPressed()
    {
        snipFront = context.Frontmost();
        snip.Arm();
        clipboard.Paused = false;
        snipExpiry?.Dispose();
        snipExpiry = time.CreateTimer(_ => post(() => { if (!snip.Armed) clipboard.Paused = Paused; }),
            null, SnipSession.Window + TimeSpan.FromMilliseconds(1), Timeout.InfiniteTimeSpan);
        if (snips?.Launch() == true) return;
        snip.Cancel();
        clipboard.Paused = Paused;
        engine.Announce(HudMessages.SnippingToolFailed);
    }

    /// <summary>Sets the shortcut (null turns it off). Returns an error and keeps the old one when another app holds it.</summary>
    public string? SetHotkey(KeyCombo? combo)
    {
        if (combo is not { } wanted)
        {
            hotkey?.Unregister();
            settings.Hotkey = null;
            HotkeyNotice = null;
            return null;
        }
        if (hotkey is null || hotkey.Register(wanted))
        {
            settings.Hotkey = wanted;
            HotkeyNotice = null;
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
            HotkeyNotice = null;
            return;
        }
        HotkeyNotice = hotkey.Register(combo) ? null : TakenNotice(combo);
    }

    // --- Account ---------------------------------------------------------------------------

    /// <summary>Signs in and stores the device token. False on failure, with <see cref="SignInError"/> set.</summary>
    public async Task<bool> SignInAsync(string email, string password, string deviceName)
    {
        SignInBusy = true;
        SignInError = null;
        try
        {
            email = email.Trim();
            var result = await api.SignInAsync(email, password, deviceName);
            try { tokens.Save(result.Token); }
            catch (Exception e)
            {
                Log.Error("sign-in not saved to Credential Manager: {E}", e);
                SignInError = TokenSaveFailed;
                return false;
            }
            SetSignedIn(true);
            Account = new Account(email, result.EmailVerified);
            queue.ResumeAfterSignIn();
            await LoadAccountAsync();
            if (running is not null) StartRealtime();
            return true;
        }
        catch (ApiException e)
        {
            SignInError = SignInMessage(e);
            return false;
        }
        finally { SignInBusy = false; }
    }

    /// <summary>Forgets the token here; no API call. Captures stay, and queued ones wait for the next sign-in.</summary>
    public void SignOut()
    {
        tokens.Delete();
        Account = null;
        SetSignedIn(false);
        Fire(StopRealtimeAsync, "stopping live updates");
    }

    /// <summary>Reads /me: a 401 signs out; offline keeps what's known ("Signed in (offline)").</summary>
    public async Task LoadAccountAsync()
    {
        try
        {
            var me = await api.MeAsync();
            post(() => Account = me);
            if (me.EmailVerified) queue.Kick();
        }
        catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
        {
            post(SignOut);
        }
        catch (ApiException)
        {
            post(() => { if (Account is null && tokens.Read() is not null) Account = new Account("", true); });
        }
    }

    async Task AfterRecordChangeAsync(CaptureRecord record)
    {
        await SignOutIfTokenRevokedAsync();
        if (record.Status == CaptureStatus.Uploaded) await RefreshAccountIfStaleAsync();
    }

    /// <summary>
    /// A 401 from the queue usually means the token was revoked on the web, but it can come from a
    /// request that left before a fresh sign-in: ask the server before deleting anything.
    /// </summary>
    public async Task SignOutIfTokenRevokedAsync()
    {
        if (!queue.SignedOut || tokens.Read() is null) return;
        try
        {
            await api.MeAsync();
            queue.ResumeAfterSignIn();
        }
        catch (ApiException e) when (e.Kind == ApiErrorKind.Unauthorized)
        {
            post(SignOut);
            engine.Announce(HudMessages.SignedOut);
        }
        catch (ApiException) { /* offline: the next kick or sign-in sorts it out */ }
    }

    /// <summary>Waking from sleep: retry uploads now, and refresh a stale account.</summary>
    public async Task OnResumeAsync()
    {
        folder.Apply(settings.FolderWatch);
        queue.Kick();
        await RefreshAccountIfStaleAsync();
    }

    /// <summary>After an offline launch, or while waiting on verification, the account details are stale.</summary>
    async Task RefreshAccountIfStaleAsync()
    {
        if (Account is { } a && (a.Email.Length == 0 || !a.EmailVerified)) await LoadAccountAsync();
    }

    void SetSignedIn(bool value)
    {
        SignedIn = value;
        engine.SignedIn = value;
        TrayState = ComputeTrayState(Paused, value, store.Records);
    }

    public static string SignInMessage(ApiException e) => e.Kind switch
    {
        ApiErrorKind.InvalidLogin => "That email and password don't match an account.",
        ApiErrorKind.RateLimited => "Too many sign-in attempts. Wait 15 minutes and try again.",
        ApiErrorKind.Network => "Can't reach api.sampleimages.com. Check your connection.",
        _ => "Sign-in failed. Try again in a minute.",
    };

    public static TrayState ComputeTrayState(bool paused, bool signedIn, IReadOnlyList<CaptureRecord> records)
    {
        if (paused) return TrayState.Paused;
        if (!signedIn || records.Any(r => r.Status is CaptureStatus.Failed or CaptureStatus.Held)) return TrayState.Warning;
        if (records.Any(r => r.Status == CaptureStatus.Queued || r.Status == CaptureStatus.Uploading)) return TrayState.Uploading;
        return TrayState.Idle;
    }
}
