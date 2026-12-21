using Capture.Core;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>The folder shares wait in (one subfolder per share) until the running copy has stored them.</summary>
public static class ShareInbox
{
    /// <summary>A share still being written: skipped until <see cref="ShareReceiver"/> renames it.</summary>
    public const string PartialSuffix = ".partial";

    public static string For(string dataRoot) => Path.Combine(dataRoot, "share");

    /// <summary>
    /// Images still waiting in complete share folders, oldest first: left by a share that arrived while
    /// Capture was starting or busy. Files at the inbox's top level are never ours, so they're ignored.
    /// </summary>
    public static IReadOnlyList<string> Pending(string inbox) => Directory.Exists(inbox)
        ? [.. new DirectoryInfo(inbox).EnumerateDirectories()
            .Where(d => !d.Name.EndsWith(PartialSuffix, StringComparison.OrdinalIgnoreCase))
            .SelectMany(d => d.EnumerateFiles("*", SearchOption.AllDirectories))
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

    /// <summary>Deletes the share folders holding <paramref name="paths"/>, once they're stored. Never the inbox itself.</summary>
    public static void Remove(string inbox, IEnumerable<string> paths)
    {
        foreach (var folder in paths.Where(p => Contains(inbox, p)).Select(Path.GetDirectoryName).Distinct())
            if (folder is not null && Contains(inbox, folder)) TryDelete(folder);
    }

    /// <summary>A share still being written after this long was abandoned (Capture.Share.exe killed mid-copy).</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(10);

    /// <summary>Deletes abandoned <see cref="PartialSuffix"/> folders; how many it deleted.</summary>
    public static int RemoveStalePartials(string inbox, DateTime nowUtc)
    {
        if (!Directory.Exists(inbox)) return 0;
        var stale = new DirectoryInfo(inbox).EnumerateDirectories("*" + PartialSuffix)
            .Where(d => nowUtc - d.LastWriteTimeUtc > StaleAfter).ToList();
        foreach (var folder in stale) TryDelete(folder.FullName);
        return stale.Count(d => !Directory.Exists(d.FullName));
    }

    internal static void TryDelete(string folder)
    {
        try { if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn("share folder not removed: {E}", e); }
    }
}
