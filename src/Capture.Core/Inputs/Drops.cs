namespace Capture.Core.Inputs;

/// <summary>
/// One image from a drop: its bytes, its file name if it had one, and the web address it came from
/// when it was dragged out of a browser (kept as the capture's url context).
/// </summary>
public sealed record DroppedImage(byte[] Data, string? Filename, string? SourceUrl);

/// <summary>One usable thing in a drop, before anything slow happens.</summary>
public abstract record DropItem
{
    /// <summary>Bytes in hand: an image file, image data, a browser's virtual file, or an inline data: image.</summary>
    public sealed record Image(DroppedImage Value) : DropItem;
    /// <summary>Only an address: <see cref="DropLoader"/> downloads it.</summary>
    public sealed record Remote(Uri Url) : DropItem;
}

/// <summary>What a Windows drag carried, read during the drop (the App reads the data object into these).</summary>
public abstract record DropEntry
{
    /// <summary>A file or folder from Explorer.</summary>
    public sealed record File(string Path) : DropEntry;
    /// <summary>Image bytes on the drag itself (PNG, or a bitmap converted to PNG).</summary>
    public sealed record ImageData(byte[] Data, string? SourceUrl) : DropEntry;
    /// <summary>A browser's dragged image as a virtual file (FileGroupDescriptorW + FileContents).</summary>
    public sealed record VirtualFile(string Name, byte[] Data, string? SourceUrl) : DropEntry;
    /// <summary>An address only (UniformResourceLocator, or text).</summary>
    public sealed record Address(string Text) : DropEntry;
    /// <summary>A bitmap (CF_DIB) as dragged: the App converts it to PNG after the drop, off the UI thread.</summary>
    public sealed record Bitmap(byte[] Dib, string? SourceUrl) : DropEntry;
}

/// <summary>
/// Turns what a drag carried into drop items, in order (BEHAVIOR.md §14.2): image files (read,
/// never changed), image data, virtual files judged by their bytes, an inline data: image, or an
/// http(s) address to download. Anything else (other files, folders, text, other schemes) is skipped.
/// </summary>
public static class DropReader
{
    /// <summary>Larger files are skipped: nothing that size uploads (the API takes 25 MB), and reading it costs memory.</summary>
    public const long DefaultMaxFileBytes = 200L * 1024 * 1024;
    /// <summary>A data: image of 25 MB is about 34 MB of base64.</summary>
    public const int MaxDataUrlLength = 36 * 1024 * 1024;

    public static (IReadOnlyList<DropItem> Items, int Skipped) Items(IEnumerable<DropEntry> entries, long maxFileBytes = DefaultMaxFileBytes)
    {
        var items = new List<DropItem>();
        var skipped = 0;
        foreach (var entry in entries)
        {
            DropItem? item = entry switch
            {
                DropEntry.File f => FromFile(f.Path, maxFileBytes),
                DropEntry.ImageData d when d.Data.Length > 0 => new DropItem.Image(new DroppedImage(d.Data, null, d.SourceUrl)),
                DropEntry.VirtualFile v when RemoteImageFetcher.LooksLikeImage(v.Data) =>
                    new DropItem.Image(new DroppedImage(v.Data, v.Name.Length > 0 ? v.Name : null, v.SourceUrl)),
                DropEntry.Address a => FromAddress(a.Text.Trim()),
                _ => null,
            };
            if (item is null) skipped++;
            else items.Add(item);
        }
        return (items, skipped);
    }

    static DropItem? FromFile(string path, long maxBytes)
    {
        if (!ImageFiles.IsImageExtension(path) || !System.IO.File.Exists(path)) return null;
        try
        {
            // Read only, sharing with whoever else has it open.
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length > maxBytes) return null;
            var data = new byte[stream.Length];
            stream.ReadExactly(data);
            return data.Length > 0 ? new DropItem.Image(new DroppedImage(data, Path.GetFileName(path), null)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OutOfMemoryException)
        {
            Log.Warn("dropped file unreadable: {E}", e);
            return null;
        }
    }

    static DropItem? FromAddress(string text)
    {
        if (text.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
        {
            if (text.Length > MaxDataUrlLength) return null;
            var comma = text.IndexOf(',');
            if (comma < 0 || !text[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
            try
            {
                var data = Convert.FromBase64String(text[(comma + 1)..]);
                return RemoteImageFetcher.LooksLikeImage(data) ? new DropItem.Image(new DroppedImage(data, null, null)) : null;
            }
            catch (FormatException) { return null; }
        }
        return Uri.TryCreate(text, UriKind.Absolute, out var url) && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)
            ? new DropItem.Remote(url) : null;
    }
}

/// <summary>The slow half of a drop: downloads addresses, keeping drop order.</summary>
public static class DropLoader
{
    public static async Task<(IReadOnlyList<DroppedImage> Images, int Skipped, int FailedDownloads)> LoadAsync(
        IReadOnlyList<DropItem> items, IRemoteImageFetcher fetcher, CancellationToken ct = default)
    {
        var images = new List<DroppedImage>();
        int skipped = 0, failed = 0;
        foreach (var item in items)
        {
            switch (item)
            {
                case DropItem.Image image:
                    images.Add(image.Value);
                    break;
                case DropItem.Remote remote:
                    try
                    {
                        var data = await fetcher.FetchAsync(remote.Url, ct);
                        var name = Uri.UnescapeDataString(remote.Url.Segments[^1]).Trim('/');
                        images.Add(new DroppedImage(data, name.Length == 0 ? null : name, remote.Url.AbsoluteUri));
                    }
                    catch (RemoteImageFetchException e) when (e.Failure == RemoteImageFailure.NotImage) { skipped++; }
                    catch (RemoteImageFetchException e)
                    {
                        Log.Info("a drop download failed ({F})", e.Failure);
                        failed++;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // One broken item mustn't lose the rest of the drop.
                        Log.Warn("a drop download failed: {E}", e);
                        failed++;
                    }
                    break;
            }
        }
        return (images, skipped, failed);
    }
}
