using System.Runtime.InteropServices;
using Capture.Core;
using Capture.Core.Inputs;
using Capture.Core.Settings;

namespace Capture.App.Platform;

/// <summary>
/// Watches the Screenshots folder for new image files (BEHAVIOR.md §2.2). It only ever reads:
/// files are never moved, renamed, modified or deleted. Files already there when watching starts
/// aren't new. A file is handed on once its size has held for two checks. The folder is looked up
/// again every minute, since OneDrive can move it and it may not exist yet.
/// </summary>
public sealed partial class ScreenshotFolder : IScreenshotFolder, IDisposable
{
    readonly Func<string?> locate;
    readonly TimeProvider time;
    readonly TimeSpan settle;
    readonly TimeSpan recheck;
    readonly Lock gate = new();
    readonly HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, (long Size, int Stable)> pending = new(StringComparer.OrdinalIgnoreCase);
    FileSystemWatcher? watcher;
    ITimer? settleTimer;
    ITimer? recheckTimer;
    FolderWatchMode mode = FolderWatchMode.Off;
    string? path;

    public ScreenshotFolder(Func<string?> locate, TimeProvider time, TimeSpan? settle = null, TimeSpan? recheck = null)
    {
        this.locate = locate;
        this.time = time;
        this.settle = settle ?? TimeSpan.FromMilliseconds(500);
        this.recheck = recheck ?? TimeSpan.FromSeconds(60);
    }

    public event Action<string>? FileAppeared;

    public string? Path { get { lock (gate) return path; } }
    public bool Watching { get { lock (gate) return watcher is not null; } }

    public void Apply(FolderWatchMode newMode)
    {
        lock (gate)
        {
            mode = newMode;
            recheckTimer ??= time.CreateTimer(_ => Reevaluate(), null, recheck, recheck);
        }
        Reevaluate();
    }

    /// <summary>Starts, stops or moves the watch to match the mode and where the folder is now.</summary>
    public void Reevaluate()
    {
        var target = Mode == FolderWatchMode.Off ? null : SafeLocate();
        lock (gate)
        {
            path = target ?? path;
            if (target is null || !Directory.Exists(target)) { StopLocked(); return; }
            if (watcher is not null && string.Equals(watcher.Path, target, StringComparison.OrdinalIgnoreCase)) return;
            StopLocked();
            StartLocked(target);
        }
    }

    FolderWatchMode Mode { get { lock (gate) return mode; } }

    string? SafeLocate()
    {
        try { return locate(); }
        catch (Exception e) { Log.Warn("Screenshots folder lookup failed: {E}", e); return null; }
    }

    void StartLocked(string folder)
    {
        try
        {
            // Whatever is there already isn't new.
            seen.Clear();
            pending.Clear();
            foreach (var file in Directory.EnumerateFiles(folder)) seen.Add(file);
            var w = new FileSystemWatcher(folder)
            {
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite | NotifyFilters.CreationTime,
                IncludeSubdirectories = false,
                InternalBufferSize = 64 * 1024,
            };
            w.Created += (_, _) => Scan();
            w.Changed += (_, _) => Scan();
            w.Renamed += (_, _) => Scan();
            w.Error += (_, e) => { Log.Warn("Screenshots folder watch error: {E}", e.GetException()); Scan(); };
            w.EnableRaisingEvents = true;
            watcher = w;
            path = folder;
            settleTimer = time.CreateTimer(_ => CheckSizes(), null, settle, settle);
            Log.Info("watching the Screenshots folder");
        }
        catch (Exception e) when (e is IOException or ArgumentException or UnauthorizedAccessException)
        {
            Log.Warn("can't watch the Screenshots folder: {E}", e);
            StopLocked();
        }
    }

    void StopLocked()
    {
        watcher?.Dispose();
        watcher = null;
        settleTimer?.Dispose();
        settleTimer = null;
        pending.Clear();
    }

    /// <summary>Lists new image files and starts watching their size.</summary>
    void Scan()
    {
        lock (gate)
        {
            if (watcher is null) return;
            try
            {
                foreach (var info in new DirectoryInfo(watcher.Path).EnumerateFiles())
                {
                    var file = info.FullName;
                    if (seen.Contains(file) || pending.ContainsKey(file)) continue;
                    if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System | FileAttributes.Directory)) != 0) continue;
                    if (!ImageFiles.IsImageExtension(file)) continue;
                    pending[file] = (info.Length, 0);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("Screenshots folder scan failed: {E}", e); }
        }
    }

    /// <summary>Hands on each pending file once its size has held across two checks.</summary>
    void CheckSizes()
    {
        List<string> ready = [];
        lock (gate)
        {
            if (watcher is null || pending.Count == 0) return;
            foreach (var (file, state) in pending.ToList())
            {
                var info = new FileInfo(file);
                if (!info.Exists) { pending.Remove(file); continue; }
                // It may have been hidden after it was created: check again before handing it on.
                if ((info.Attributes & (FileAttributes.Hidden | FileAttributes.System)) != 0)
                {
                    pending.Remove(file);
                    seen.Add(file);
                    continue;
                }
                if (info.Length != state.Size) { pending[file] = (info.Length, 0); continue; }
                if (state.Stable + 1 >= 2)
                {
                    pending.Remove(file);
                    seen.Add(file);
                    ready.Add(file);
                }
                else pending[file] = (info.Length, state.Stable + 1);
            }
        }
        foreach (var file in ready)
        {
            Log.Info("new file in the Screenshots folder");
            FileAppeared?.Invoke(file);
        }
    }

    /// <summary>FOLDERID_Screenshots (OneDrive may have moved it), whether or not it exists yet.</summary>
    public static string? LocateScreenshots()
    {
        var screenshots = new Guid("b7bede81-df94-4682-a7d8-57a52620b86f");
        const uint dontVerify = 0x00004000;
        if (SHGetKnownFolderPath(screenshots, dontVerify, 0, out var ptr) != 0) return null;
        try { return Marshal.PtrToStringUni(ptr); }
        finally { Marshal.FreeCoTaskMem(ptr); }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);

    public void Dispose()
    {
        lock (gate)
        {
            recheckTimer?.Dispose();
            recheckTimer = null;
            StopLocked();
        }
    }
}
