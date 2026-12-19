using System.Text.Json;
using Capture.Core.Store;

namespace Capture.Core.Tests;

public sealed class LocalStoreTests : IDisposable
{
    readonly string root = Fixtures.TempDir();
    public void Dispose() => Directory.Delete(root, recursive: true);

    [Fact]
    public async Task PersistsAcrossReload()
    {
        var record = Fixtures.Record(ocr: "hello");
        await (await LocalStore.OpenAsync(root)).AddAsync(record, "img"u8.ToArray(), "th"u8.ToArray());

        var reloaded = await LocalStore.OpenAsync(root);
        Assert.Equal([record.Id], reloaded.Records.Select(r => r.Id));
        Assert.Equal("hello", reloaded.Records[0].Meta.Ocr);
        Assert.Equal(record, reloaded.Records[0]);
        Assert.Equal("img"u8.ToArray(), File.ReadAllBytes(reloaded.ImagePath(record)));
    }

    [Fact]
    public async Task NewestFirst()
    {
        var store = await LocalStore.OpenAsync(root);
        var old = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(100));
        var @new = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(200));
        await store.AddAsync(@new, [], []);
        await store.AddAsync(old, [], []);
        Assert.Equal([@new.Id, old.Id], store.Records.Select(r => r.Id));
    }

    [Fact]
    public async Task PrunesToFiftyKeepsUnuploaded()
    {
        var store = await LocalStore.OpenAsync(root);
        var queued = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(1), status: CaptureStatus.Queued);
        await store.AddAsync(queued, "q"u8.ToArray(), []);
        var uploaded = new List<CaptureRecord>();
        for (var i = 0; i < 55; i++)
        {
            var r = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(1000 + i), status: CaptureStatus.Uploaded);
            uploaded.Add(r);
            await store.AddAsync(r, "i"u8.ToArray(), "t"u8.ToArray());
        }
        var ids = store.Records.Select(r => r.Id).ToHashSet();
        Assert.Equal(51, ids.Count);
        Assert.Contains(queued.Id, ids);
        foreach (var r in uploaded.Take(5))
        {
            Assert.DoesNotContain(r.Id, ids);
            Assert.False(File.Exists(store.ImagePath(r)));
            Assert.False(File.Exists(store.ThumbPath(r)));
        }
        Assert.True(File.Exists(store.ImagePath(queued)));
    }

    [Fact]
    public async Task FailedSaveChangesNothing()
    {
        var store = await LocalStore.OpenAsync(root);
        var first = new List<CaptureRecord>();
        for (var i = 0; i < LocalStore.Keep; i++)
        {
            var r = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(1000 + i), status: CaptureStatus.Uploaded);
            first.Add(r);
            await store.AddAsync(r, "i"u8.ToArray(), "t"u8.ToArray());
        }
        var extra = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(5000), status: CaptureStatus.Uploaded);
        // Something else (antivirus, the indexer) holds records.json: the save can't replace it.
        using (File.Open(Path.Combine(root, "records.json"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            // Windows reports a locked target as a sharing violation or as access denied.
            var e = await Assert.ThrowsAnyAsync<Exception>(() => store.AddAsync(extra, "x"u8.ToArray(), "y"u8.ToArray()));
            Assert.True(e is IOException or UnauthorizedAccessException, e.GetType().Name);
        }
        Assert.Equal(LocalStore.Keep, store.Records.Count);
        Assert.Null(store.Find(extra.Id));
        Assert.False(File.Exists(store.ImagePath(extra)));
        // The oldest would have been pruned; with the save failed its files are still there.
        Assert.True(File.Exists(store.ImagePath(first[0])));
    }

    [Fact]
    public async Task FindsByPixelHash()
    {
        var store = await LocalStore.OpenAsync(root);
        var r = Fixtures.Record(pixelHash: "abc123");
        await store.AddAsync(r, [], []);
        Assert.Equal(r.Id, store.FindByPixelHash("abc123")?.Id);
        Assert.Null(store.FindByPixelHash("nope"));
    }

    [Fact]
    public async Task UpdatePersists()
    {
        var r = Fixtures.Record();
        await (await LocalStore.OpenAsync(root)).AddAsync(r, [], []);
        var updated = await (await LocalStore.OpenAsync(root)).UpdateAsync(r.Id, x => x with { Status = new CaptureStatus.Failed("Too big") });
        Assert.Equal(new CaptureStatus.Failed("Too big"), updated?.Status);
        Assert.Equal(new CaptureStatus.Failed("Too big"), (await LocalStore.OpenAsync(root)).Records[0].Status);
        Assert.Null(await (await LocalStore.OpenAsync(root)).UpdateAsync(Guid.NewGuid(), x => x));
    }

    [Fact]
    public async Task QueuedSurvivesRestart()
    {
        var r = Fixtures.Record(status: CaptureStatus.Uploading);
        await (await LocalStore.OpenAsync(root)).AddAsync(r, [], []);
        Assert.Equal(CaptureStatus.Queued, (await LocalStore.OpenAsync(root)).Records[0].Status);
    }

    [Fact]
    public async Task RemoveDeletesOnlyItsOwnFiles()
    {
        var store = await LocalStore.OpenAsync(root);
        var r = Fixtures.Record();
        await store.AddAsync(r, "i"u8.ToArray(), "t"u8.ToArray());
        var outside = Path.Combine(root, "keep.txt");
        File.WriteAllText(outside, "x");
        await store.RemoveAsync(r.Id);
        Assert.Empty(store.Records);
        Assert.False(File.Exists(store.ImagePath(r)));
        Assert.True(File.Exists(outside));
        Assert.Empty((await LocalStore.OpenAsync(root)).Records);
    }

    [Fact]
    public async Task RecordsJsonShape()
    {
        var store = await LocalStore.OpenAsync(root);
        var r = Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeMilliseconds(1_797_242_220_500), status: new CaptureStatus.Failed("x"));
        await store.AddAsync(r, [], []);
        var json = JsonDocument.Parse(File.ReadAllText(Path.Combine(root, "records.json"))).RootElement[0];
        Assert.Equal("""{"failed":{"_0":"x"}}""", json.GetProperty("status").GetRawText());
        Assert.Equal(r.Id.ToString().ToUpperInvariant(), json.GetProperty("id").GetString());
        Assert.False(json.TryGetProperty("remote", out _));
        Assert.Equal(1_797_242_220.5, json.GetProperty("createdAt").GetDouble());
        Assert.Equal("clipboard", json.GetProperty("source").GetString());
        Assert.Equal("screenshot", json.GetProperty("kind").GetString());
        Assert.Equal(1_797_242_220, json.GetProperty("meta").GetProperty("createdAt").GetInt64());
    }

    [Fact]
    public async Task EveryStatusRoundTrips()
    {
        var store = await LocalStore.OpenAsync(root);
        CaptureStatus[] all = [CaptureStatus.Queued, CaptureStatus.Uploading, CaptureStatus.Uploaded,
            new CaptureStatus.Failed("f"), new CaptureStatus.Held("h")];
        var records = all.Select((s, i) => Fixtures.Record(createdAt: DateTimeOffset.FromUnixTimeSeconds(100 - i), status: s)).ToList();
        foreach (var r in records) await store.AddAsync(r, [], []);
        var reloaded = (await LocalStore.OpenAsync(root)).Records.Select(r => r.Status).ToList();
        Assert.Equal([CaptureStatus.Queued, CaptureStatus.Queued, CaptureStatus.Uploaded, new CaptureStatus.Failed("f"), new CaptureStatus.Held("h")], reloaded);
        Assert.True(records[4].IsPending);
        Assert.False(records[3].IsPending);
    }

    [Fact]
    public async Task MalformedIdStartsEmptyAndKeepsTheFile()
    {
        var store = await LocalStore.OpenAsync(root);
        await store.AddAsync(Fixtures.Record(), [], []);
        var path = Path.Combine(root, "records.json");
        var json = File.ReadAllText(path);
        File.WriteAllText(path, System.Text.RegularExpressions.Regex.Replace(json, "\"id\":\"[^\"]+\"", "\"id\":\"not-a-guid\""));
        Assert.Empty((await LocalStore.OpenAsync(root)).Records);
        Assert.True(File.Exists(path + ".bad"));
    }

    [Fact]
    public async Task CorruptRecordsFileStartsEmptyAndKeepsTheFile()
    {
        File.WriteAllText(Path.Combine(root, "records.json"), "{not json");
        var store = await LocalStore.OpenAsync(root);
        Assert.Empty(store.Records);
        Assert.Equal("{not json", File.ReadAllText(Path.Combine(root, "records.json.bad")));
        await store.AddAsync(Fixtures.Record(), [], []);
        Assert.Single((await LocalStore.OpenAsync(root)).Records);
    }
}
