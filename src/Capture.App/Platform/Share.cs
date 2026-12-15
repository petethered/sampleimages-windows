using System.IO.Pipes;
using Capture.Core;
using Capture.Core.Inputs;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.ShareTarget;
using Windows.Storage;

namespace Capture.App.Platform;

/// <summary>One file handed over by the Share window.</summary>
public sealed record SharedFile(string Name, Func<Task<Stream>> OpenAsync);

/// <summary>What another app shared with Capture (a <see cref="ShareOperation"/> in the real app).</summary>
public interface ISharedData
{
    Task<IReadOnlyList<SharedFile>> FilesAsync();
    /// <summary>A bitmap, for apps that share pixels rather than a file; null when there's none.</summary>
    Task<Stream?> BitmapAsync();
    /// <summary>Tells the sharing app we're done: its temporary file may go away after this.</summary>
    void ReportCompleted();
}

/// <summary>
/// Copies what was shared into the inbox (<c>%LOCALAPPDATA%\Capture\share\&lt;id&gt;\</c>) before telling
/// the sharing app it's done, since a Snipping Tool file can vanish afterwards. Only images are kept;
/// a bitmap is used when no image file came with the share.
/// </summary>
public static class ShareReceiver
{
    public static async Task<IReadOnlyList<string>> CollectAsync(ISharedData data, string inbox)
    {
        var folder = Path.Combine(inbox, Guid.NewGuid().ToString("N"));
        var paths = new List<string>();
        try
        {
            Directory.CreateDirectory(folder);
            foreach (var file in await data.FilesAsync())
            {
                if (!ImageFiles.IsImageExtension(file.Name)) continue;
                try
                {
                    var path = Unique(folder, SafeName(file.Name));
                    await using var source = await file.OpenAsync();
                    await using var target = File.Create(path);
                    await source.CopyToAsync(target);
                    paths.Add(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("a shared file couldn't be read: {E}", e.GetType().Name); }
            }
            if (paths.Count == 0 && await data.BitmapAsync() is { } bitmap)
            {
                await using (bitmap)
                {
                    using var bytes = new MemoryStream();
                    await bitmap.CopyToAsync(bytes);
                    var path = Path.Combine(folder, "Shared image" + Extension(bytes.GetBuffer()));
                    await File.WriteAllBytesAsync(path, bytes.ToArray());
                    paths.Add(path);
                }
            }
        }
        catch (Exception e) { Log.Error("share not read: {E}", e); }
        finally
        {
            data.ReportCompleted();
            if (paths.Count == 0) TryDelete(folder);
        }
        return paths;
    }

    static string SafeName(string name)
    {
        var bare = Path.GetFileName(name);
        foreach (var bad in Path.GetInvalidFileNameChars()) bare = bare.Replace(bad, '_');
        return bare.Length == 0 ? "Shared image.png" : bare;
    }

    static string Unique(string folder, string name)
    {
        var path = Path.Combine(folder, name);
        for (var n = 2; File.Exists(path); n++)
            path = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(name)} ({n}){Path.GetExtension(name)}");
        return path;
    }

    static string Extension(byte[] head) => head switch
    {
        [0xFF, 0xD8, ..] => ".jpg",
        [(byte)'B', (byte)'M', ..] => ".bmp",
        [(byte)'G', (byte)'I', (byte)'F', ..] => ".gif",
        _ => ".png",
    };

    internal static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("share folder not removed: {E}", e.GetType().Name); }
    }
}

/// <summary>The folder shares wait in until the running copy has stored them.</summary>
public static class ShareInbox
{
    public static string For(string dataRoot) => Path.Combine(dataRoot, "share");

    /// <summary>Images still waiting, oldest share first: left by a share that arrived while Capture was starting.</summary>
    public static IReadOnlyList<string> Pending(string inbox) => Directory.Exists(inbox)
        ? [.. new DirectoryInfo(inbox).EnumerateFiles("*", SearchOption.AllDirectories)
            .Where(f => ImageFiles.IsImageExtension(f.Name)).OrderBy(f => f.CreationTimeUtc).Select(f => f.FullName)]
        : [];

    /// <summary>True when <paramref name="path"/> is inside <paramref name="inbox"/> (after resolving "..").</summary>
    public static bool Contains(string inbox, string path)
    {
        try
        {
            var root = Path.GetFullPath(inbox).TrimEnd('\\') + '\\';
            return Path.GetFullPath(path).StartsWith(root, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return false; }
    }

    /// <summary>Deletes the share folders holding <paramref name="paths"/>, once they're stored.</summary>
    public static void Remove(IEnumerable<string> paths, string inbox)
    {
        foreach (var folder in paths.Where(p => Contains(inbox, p)).Select(Path.GetDirectoryName).Distinct())
            if (folder is not null && Contains(inbox, folder)) ShareReceiver.TryDelete(folder);
    }
}

/// <summary>
/// A share that starts a second Capture.exe hands its files to the running copy over a named pipe
/// (current user only), then exits. The running copy only accepts paths inside its share inbox, so no
/// other process can make it upload an arbitrary file.
/// </summary>
public static class ShareHandoff
{
    public const string PipeName = "com.meezer.capturesampleimages.share";
    static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);

    public static IDisposable Listen(string pipeName, string inbox, Action<IReadOnlyList<string>> received)
    {
        var stop = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(pipeName, PipeDirection.In, NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                    await server.WaitForConnectionAsync(stop.Token);
                    using var reader = new StreamReader(server);
                    var text = await reader.ReadToEndAsync(stop.Token);
                    var paths = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Where(p => ShareInbox.Contains(inbox, p)).ToList();
                    if (paths.Count > 0) received(paths);
                }
                catch (OperationCanceledException) { return; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("share pipe: {E}", e.GetType().Name); await Task.Delay(500); }
            }
        });
        return stop;
    }

    /// <summary>False when no copy is listening (Capture isn't running yet).</summary>
    public static async Task<bool> TrySendAsync(string pipeName, IReadOnlyList<string> paths)
    {
        try
        {
            await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await client.ConnectAsync((int)ConnectTimeout.TotalMilliseconds);
            await using var writer = new StreamWriter(client);
            await writer.WriteAsync(string.Join('\n', paths));
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException) { return false; }
    }
}

/// <summary>The Share window started this process: Windows passes a live <see cref="ShareOperation"/>.</summary>
public static class ShareActivation
{
    /// <summary>The share, when this launch is one; null for a normal start or a build without package identity.</summary>
    public static ISharedData? Current()
    {
        try
        {
            return AppInstance.GetActivatedEventArgs() is ShareTargetActivatedEventArgs share ? new ShareOperationData(share.ShareOperation) : null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    sealed class ShareOperationData(ShareOperation operation) : ISharedData
    {
        public async Task<IReadOnlyList<SharedFile>> FilesAsync()
        {
            if (!operation.Data.Contains(StandardDataFormats.StorageItems)) return [];
            var items = await operation.Data.GetStorageItemsAsync();
            return [.. items.OfType<StorageFile>().Select(f => new SharedFile(f.Name, async () => (await f.OpenReadAsync()).AsStreamForRead()))];
        }

        public async Task<Stream?> BitmapAsync()
        {
            if (!operation.Data.Contains(StandardDataFormats.Bitmap)) return null;
            var reference = await operation.Data.GetBitmapAsync();
            return (await reference.OpenReadAsync()).AsStreamForRead();
        }

        public void ReportCompleted() => operation.ReportCompleted();
    }
}
