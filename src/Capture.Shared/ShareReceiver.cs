using Capture.Core;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>
/// Copies what was shared into the inbox (<c>%LOCALAPPDATA%\Capture\share\&lt;id&gt;\</c>) before telling
/// the sharing app it's done, since a Snipping Tool file can vanish afterwards. Only images are kept; a
/// bitmap is used when no image file came with the share. The copy is written under a
/// <see cref="ShareInbox.PartialSuffix"/> name and renamed when complete, so a starting app never
/// picks up half a share.
/// </summary>
public static class ShareReceiver
{
    public static async Task<IReadOnlyList<string>> CollectAsync(ISharedData data, string inbox)
    {
        var id = Guid.NewGuid().ToString("N");
        var partial = Path.Combine(inbox, id + ShareInbox.PartialSuffix);
        var names = new List<string>();
        try
        {
            Directory.CreateDirectory(partial);
            foreach (var file in await data.FilesAsync())
            {
                if (!ImageFiles.IsImageExtension(file.Name)) continue;
                try
                {
                    var path = Unique(partial, SafeName(file.Name));
                    await using var source = await file.OpenAsync();
                    await using var target = File.Create(path);
                    await source.CopyToAsync(target);
                    names.Add(Path.GetFileName(path));
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("a shared file couldn't be read: {E}", e); }
            }
            if (names.Count == 0 && await data.BitmapAsync() is { } bitmap)
            {
                await using (bitmap)
                {
                    using var bytes = new MemoryStream();
                    await bitmap.CopyToAsync(bytes);
                    var name = "Shared image" + Extension(bytes.GetBuffer());
                    await File.WriteAllBytesAsync(Path.Combine(partial, name), bytes.ToArray());
                    names.Add(name);
                }
            }
        }
        catch (Exception e) { Log.Error("share not read: {E}", e); }
        finally { data.ReportCompleted(); }

        if (names.Count == 0)
        {
            ShareInbox.TryDelete(partial);
            return [];
        }
        var folder = Path.Combine(inbox, id);
        try { Directory.Move(partial, folder); }
        catch (IOException e)
        {
            Log.Error("share not moved into the inbox: {E}", e);
            ShareInbox.TryDelete(partial);
            return [];
        }
        return [.. names.Select(n => Path.Combine(folder, n))];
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
}
