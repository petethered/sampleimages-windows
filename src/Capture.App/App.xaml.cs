using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Capture.App.Platform;
using Capture.App.UI;
using Capture.App.ViewModels;
using Capture.Core;
using Capture.Core.Api;
using Capture.Core.Image;
using Capture.Core.Realtime;
using Capture.Core.Settings;
using Capture.Core.Store;
using Microsoft.Win32;

namespace Capture.App;

/// <summary>The composition root: builds the pieces, wires them, and keeps one instance per user.</summary>
public partial class App : Application
{
    const string InstanceName = @"Local\com.meezer.capturesampleimages";
    /// <summary>Set by a second launch: the running copy opens its flyout.</summary>
    const string OpenSignal = @"Local\com.meezer.capturesampleimages.open";

    Mutex? instance;
    EventWaitHandle? openSignal;
    IDisposable? shareListener;
    HiddenWindow? hidden;
    GlobalHotkey? hotkey;
    AppModel? model;
    TrayIcon? tray;
    Hud? hud;
    Flyout? flyout;
    SettingsWindow? settingsWindow;
    string root = "";

    /// <summary>The name people read. The assembly, data folder and package ID keep "Capture" (API-CHANGES.md item 4).</summary>
    internal const string ProductName = "SampleImages";
    internal const string StartFailedMessage = "SampleImages couldn't start. Restart your PC and try again; if it keeps happening, reinstall SampleImages.";

    /// <summary>%LOCALAPPDATA%\Capture, or CAPTURE_DATA_DIR (development only, to run against a scratch folder).</summary>
    public static string DataRoot() =>
        Environment.GetEnvironmentVariable("CAPTURE_DATA_DIR") is { Length: > 0 } dev ? dev : LocalStore.DefaultRoot;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        instance = new Mutex(initiallyOwned: true, InstanceName, out var first);
        if (!first)
        {
            // Already running: ask that copy to open its flyout, and leave.
            if (EventWaitHandle.TryOpenExisting(OpenSignal, out var signal)) { signal.Set(); signal.Dispose(); }
            Shutdown();
            return;
        }

        root = DataRoot();
        Directory.CreateDirectory(root);
        Log.Sink = new FileLogSink(Path.Combine(root, "logs"), TimeProvider.System);
        DispatcherUnhandledException += OnUnhandled;
        Log.Info("Capture {V} starting", Log.Public(typeof(App).Assembly.GetName().Version));

        try
        {
            Theme.Apply(this);
            model = await BuildAsync(root);
            hud = new Hud();
            model.Engine.HudRequested += message => Post(() => hud.Show(message));
            flyout = new Flyout(new FlyoutViewModel(model, model.Queue, TimeProvider.System, OpenSettings, Shutdown, OpenUrl));
            tray = new TrayIcon(model, open: OpenFlyout, settings: OpenSettings, quit: Shutdown);
            model.Start();
            if (!model.Settings.FirstRunDone || e.Args.Contains("--first-run"))
            {
                model.Settings.FirstRunDone = true;
                new PinHintWindow(OpenSettings).Show();
            }
            ListenForSecondLaunch();
            ListenForShares();
            if (e.Args.Contains("--open-flyout")) OpenFlyout();
            if (e.Args.Contains("--open-settings")) OpenSettings();
        }
        catch (Exception ex)
        {
            Log.Error("startup failed: {E}", ex);
            MessageBox.Show(StartFailedMessage, ProductName, MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    async Task<AppModel> BuildAsync(string root)
    {
        var settings = AppSettings.Load(Path.Combine(root, "settings.json"));
        var tokens = new CredentialTokenStore();
        var api = new ApiClient(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, settings.ApiBase, tokens.Read);
        var store = await LocalStore.OpenAsync(root);
        var queue = new UploadQueue(store, api, TimeProvider.System);
        hidden = new HiddenWindow();
        var context = new ContextReader(new UiaAddressBar(), () => settings.BrowserAddresses, ContextReader.DefaultTimeout);
        var clipboard = new Win32Clipboard(() => hidden.Handle);
        var listener = new ClipboardListener(clipboard, context, () => settings.ExcludedBundleIDs);
        var writer = new ClipboardWriter(clipboard, listener);
        var engine = new CaptureEngine(settings, store, queue, api, new WicImageNormalizer(), new WindowsOcr(), context, writer, TimeProvider.System);
        var folder = new ScreenshotFolder(ScreenshotFolder.LocateScreenshots, TimeProvider.System);
        var realtime = new RealtimeClient(api, new HttpSseTransport(new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) }), TimeProvider.System);
        hotkey = new GlobalHotkey(hidden);
        var appModel = new AppModel(settings, tokens, api, store, queue, engine, listener, folder, context, Post, realtime,
            hotkey, new SnipLauncher(), TimeProvider.System, updates: new VelopackUpdates(() => Post(Shutdown)));
        listener.Listen(hidden);
        SystemEvents.PowerModeChanged += (_, args) =>
        {
            if (args.Mode == PowerModes.Resume) _ = appModel.OnResumeAsync();
        };
        return appModel;
    }

    void OpenFlyout() => flyout?.Toggle();

    /// <summary>Images from the Share window: handed over by a second launch, or left waiting in the inbox.</summary>
    void ListenForShares()
    {
        var inbox = ShareInbox.For(root);
        shareListener = ShareHandoff.Listen(ShareHandoff.PipeName, inbox, paths => _ = model!.IngestSharedAsync(paths, inbox));
        IngestWaitingShares();
    }

    /// <summary>Shares left in the inbox: at start-up, and when a share that couldn't reach the pipe launches us again.</summary>
    void IngestWaitingShares()
    {
        var inbox = ShareInbox.For(root);
        if (model is not null && ShareInbox.Pending(inbox) is { Count: > 0 } waiting) _ = model.IngestSharedAsync(waiting, inbox);
    }

    /// <summary>Opening Capture again (Start menu, a shortcut) shows the running copy's flyout.</summary>
    void ListenForSecondLaunch()
    {
        openSignal = new EventWaitHandle(false, EventResetMode.AutoReset, OpenSignal);
        var thread = new Thread(() =>
        {
            while (openSignal.WaitOne()) Dispatcher.BeginInvoke(() =>
            {
                if (flyout is { IsVisible: false }) flyout.Toggle();
                IngestWaitingShares();
            });
        }) { IsBackground = true, Name = "second launch" };
        thread.Start();
    }

    static void OpenUrl(string url)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (System.ComponentModel.Win32Exception ex) { Log.Warn("couldn't open the browser: {E}", ex); }
    }

    void OpenSettings()
    {
        if (model is null) return;
        settingsWindow ??= new SettingsWindow(new SettingsViewModel(model, LoginItem.ForCurrentUser(), root, OpenFolder,
            pickApp: PickApp, appName: AppNames.ForProcessName,
            ocrLanguages: WindowsOcr.ActiveLanguage() is { } language ? [language] : []));
        settingsWindow.ShowAndActivate();
    }

    /// <summary>"Add app…": an .exe from Program Files, or wherever the user looks.</summary>
    static string? PickApp()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Never capture from",
            Filter = "Apps (*.exe)|*.exe",
            InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
        };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    static void OpenFolder(string path)
    {
        try { System.Diagnostics.Process.Start("explorer.exe", $"\"{path}\"")?.Dispose(); }
        catch (System.ComponentModel.Win32Exception ex) { Log.Warn("couldn't open File Explorer: {E}", ex); }
    }

    /// <summary>Runs a state change on the UI thread.</summary>
    void Post(Action action)
    {
        if (Dispatcher.CheckAccess()) action();
        else Dispatcher.BeginInvoke(action);
    }

    void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("unhandled: {E}", e.Exception);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { model?.StopAsync().Wait(TimeSpan.FromSeconds(2)); } catch (AggregateException) { }
        tray?.Dispose();
        hud?.Close();
        flyout?.Close();
        shareListener?.Dispose();
        hotkey?.Dispose();
        hidden?.Dispose();
        instance?.Dispose();
        Log.Info("Capture stopped");
        base.OnExit(e);
    }
}
