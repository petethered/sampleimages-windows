namespace Capture.Core.Inputs;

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
