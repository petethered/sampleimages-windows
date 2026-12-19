using System.Text.Json;

namespace Capture.Core.Store;

/// <summary>
/// The recent captures on disk: <c>records.json</c> plus the image and thumbnail files.
/// Keeps the newest 50, and never drops one that still has to upload. Changes are serialized;
/// <see cref="Records"/> is a snapshot that's safe to read from any thread.
/// </summary>
public sealed class LocalStore
{
    public const int Keep = 50;
    const string RecordsFile = "records.json";

    readonly string root;
    readonly SemaphoreSlim gate = new(1, 1);
    volatile IReadOnlyList<CaptureRecord> all;

    LocalStore(string root, IReadOnlyList<CaptureRecord> records)
    {
        this.root = root;
        all = records;
    }

    public static string DefaultRoot =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Capture");

    public static async Task<LocalStore> OpenAsync(string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "images"));
        Directory.CreateDirectory(Path.Combine(root, "thumbs"));
        var path = Path.Combine(root, RecordsFile);
        List<CaptureRecord> loaded = [];
        if (File.Exists(path))
        {
            try
            {
                await using var stream = File.OpenRead(path);
                loaded = await JsonSerializer.DeserializeAsync(stream, StoreJson.Default.ListCaptureRecord) ?? [];
            }
            catch (Exception e) when (e is JsonException or FormatException or ArgumentException or InvalidOperationException)
            {
                // Keep the unreadable file for a look later, and start empty rather than fail to launch.
                Log.Error("records.json unreadable, kept as records.json.bad: {E}", e);
                try { File.Move(path, path + ".bad", overwrite: true); }
                catch (IOException moveError) { Log.Error("records.json.bad not written: {E}", moveError); }
            }
        }
        // An upload cut off by a quit or crash starts again.
        var records = loaded
            .Select(r => r.Status == CaptureStatus.Uploading ? r with { Status = CaptureStatus.Queued } : r)
            .OrderByDescending(r => r.CreatedAt)
            .ToList();
        return new LocalStore(root, records);
    }

    /// <summary>Newest first.</summary>
    public IReadOnlyList<CaptureRecord> Records => all;

    public CaptureRecord? Find(Guid id) => all.FirstOrDefault(r => r.Id == id);

    public CaptureRecord? FindByPixelHash(string hash) => all.FirstOrDefault(r => r.PixelHash == hash);

    public string ImagePath(CaptureRecord r) => Path.Combine(root, "images", r.ImageFile);
    public string ThumbPath(CaptureRecord r) => Path.Combine(root, "thumbs", r.ThumbFile);

    public async Task AddAsync(CaptureRecord record, byte[] image, byte[] thumb)
    {
        await gate.WaitAsync();
        try
        {
            try
            {
                await WriteAtomicAsync(ImagePath(record), image);
                await WriteAtomicAsync(ThumbPath(record), thumb);
                var next = all.Append(record).OrderByDescending(r => r.CreatedAt).ToList();
                var (kept, dropped) = Prune(next);
                // Save first: if records.json can't be written, nothing has been deleted.
                await SaveAsync(kept);
                foreach (var r in dropped) DeleteFiles(r);
            }
            catch
            {
                DeleteFiles(record);
                throw;
            }
        }
        finally { gate.Release(); }
    }

    /// <summary>Applies <paramref name="change"/> to the record and saves. Returns the updated record, or null if it's gone.</summary>
    public async Task<CaptureRecord?> UpdateAsync(Guid id, Func<CaptureRecord, CaptureRecord> change)
    {
        await gate.WaitAsync();
        try
        {
            var list = all.ToList();
            var i = list.FindIndex(r => r.Id == id);
            if (i < 0) return null;
            list[i] = change(list[i]);
            await SaveAsync(list);
            return list[i];
        }
        finally { gate.Release(); }
    }

    /// <summary>Forgets a capture and deletes its two files from the store, never anything outside it.</summary>
    public async Task RemoveAsync(Guid id)
    {
        await gate.WaitAsync();
        try
        {
            if (all.FirstOrDefault(r => r.Id == id) is not { } record) return;
            await SaveAsync(all.Where(r => r.Id != id).ToList());
            DeleteFiles(record);
        }
        finally { gate.Release(); }
    }

    /// <summary>The newest <see cref="Keep"/>, plus any older one still to upload; and the rest.</summary>
    static (List<CaptureRecord> Kept, List<CaptureRecord> Dropped) Prune(List<CaptureRecord> sorted)
    {
        var kept = new List<CaptureRecord>(Math.Min(sorted.Count, Keep + 1));
        var dropped = new List<CaptureRecord>();
        for (var i = 0; i < sorted.Count; i++)
        {
            if (i < Keep || sorted[i].IsPending) kept.Add(sorted[i]);
            else dropped.Add(sorted[i]);
        }
        return (kept, dropped);
    }

    void DeleteFiles(CaptureRecord r)
    {
        foreach (var path in new[] { ImagePath(r), ThumbPath(r) })
        {
            try { File.Delete(path); } catch (IOException e) { Log.Warn("couldn't delete a store file: {E}", e); }
        }
    }

    async Task SaveAsync(List<CaptureRecord> records)
    {
        await WriteAtomicAsync(Path.Combine(root, RecordsFile), JsonSerializer.SerializeToUtf8Bytes(records, StoreJson.Default.ListCaptureRecord));
        all = records;
    }

    static async Task WriteAtomicAsync(string path, byte[] data)
    {
        var tmp = path + ".tmp";
        await File.WriteAllBytesAsync(tmp, data);
        File.Move(tmp, path, overwrite: true);
    }
}
