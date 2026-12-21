using Capture.App.Platform;
using Capture.Core.Inputs;
using Capture.Core.Settings;
using Capture.Core.Tests;

namespace Capture.App.Tests;

public sealed class ClipboardListenerTests
{
    readonly FakeClipboard clipboard = new();
    readonly List<CopiedImage> seen = [];
    static readonly byte[] Png = ImageFixtures.Encode(ImageFixtures.Blocks(), "png");
    static readonly FrontApp Edge = new("msedge", "Microsoft Edge", "Docs");

    ClipboardListener Listener(FrontApp? front = null, IReadOnlyList<string>? excluded = null)
    {
        var l = new ClipboardListener(clipboard, new FixedContext(front), () => excluded ?? AppSettings.DefaultExcludedApps,
            retryDelay: TimeSpan.Zero);
        l.ImageCopied += i => { lock (seen) seen.Add(i); };
        return l;
    }

    [Fact]
    public async Task EmitsOnNewImage()
    {
        var w = Listener(Edge);
        await w.HandleChangeAsync();
        clipboard.Copy(new() { [ClipboardFilter.Png] = Png });
        await w.HandleChangeAsync();
        await w.HandleChangeAsync();
        var image = Assert.Single(seen);
        Assert.Equal(Png, image.Data);
        Assert.Equal(Edge, image.App);
        Assert.False(image.MarkedScreenshot);
    }

    [Fact]
    public async Task IgnoresWhatWasThereAtStart()
    {
        clipboard.Copy(new() { [ClipboardFilter.Png] = Png });
        await Listener().HandleChangeAsync();
        Assert.Empty(seen);
    }

    [Fact]
    public async Task IgnoresSelfWrite()
    {
        var w = Listener();
        var writer = new ClipboardWriter(clipboard, w);
        writer.WritePng(Png);
        await w.HandleChangeAsync();
        writer.WriteText("https://capture.sampleimages.com/i/x.png");
        await w.HandleChangeAsync();
        Assert.Empty(seen);
    }

    [Fact]
    public async Task IgnoresWhilePaused()
    {
        var w = Listener();
        w.Paused = true;
        clipboard.Copy(new() { [ClipboardFilter.Png] = Png });
        await w.HandleChangeAsync();
        w.Paused = false;
        await w.HandleChangeAsync();
        Assert.Empty(seen);
    }

    [Fact]
    public async Task IgnoresConcealedImage()
    {
        var w = Listener();
        clipboard.Copy(new() { [ClipboardFilter.ExcludeMonitor] = [], [ClipboardFilter.Png] = Png });
        await w.HandleChangeAsync();
        clipboard.Copy(new() { [ClipboardFilter.HistoryFormat] = BitConverter.GetBytes(0u), [ClipboardFilter.Png] = Png });
        await w.HandleChangeAsync();
        Assert.Empty(seen);
    }

    [Fact]
    public async Task IgnoresExcludedApp()
    {
        var w = Listener(new FrontApp("Bitwarden", "Bitwarden", "Vault"));
        clipboard.Copy(new() { [ClipboardFilter.Png] = Png });
        await w.HandleChangeAsync();
        Assert.Empty(seen);
    }

    [Fact]
    public async Task ReadsCopiedImageFile()
    {
        var dir = Directory.CreateTempSubdirectory("capture-copied-").FullName;
        try
        {
            var file = Path.Combine(dir, "photo.png");
            File.WriteAllBytes(file, Png);
            var w = Listener();
            clipboard.Copy(new() { [ClipboardFilter.Dib] = [1, 2, 3] }, "explorer", file);
            await w.HandleChangeAsync();
            Assert.Equal(Png, Assert.Single(seen).Data);
            Assert.Equal(Png, File.ReadAllBytes(file));
        }
        finally { TempFolder.Remove(dir); }
    }

    [Fact]
    public async Task DibIsConvertedToPng()
    {
        var w = Listener();
        clipboard.Copy(new() { [ClipboardFilter.DibV5] = ImageFixtures.Dib(ImageFixtures.Blocks(8, 8), alpha: 0) });
        await w.HandleChangeAsync();
        Assert.Equal([0x89, 0x50, 0x4E, 0x47], Assert.Single(seen).Data[..4]);
    }

    [Fact]
    public async Task SnippingToolOwnerSetsMarkedScreenshot()
    {
        var w = Listener();
        clipboard.Copy(new() { [ClipboardFilter.Png] = Png }, "SnippingTool");
        await w.HandleChangeAsync();
        Assert.True(Assert.Single(seen).MarkedScreenshot);
    }

    [Fact]
    public async Task RetriesWhileClipboardIsBusy()
    {
        var w = Listener();
        clipboard.Copy(new() { [ClipboardFilter.Png] = Png });
        clipboard.BusyFor = 3;
        await w.HandleChangeAsync();
        Assert.Single(seen);
        Assert.Equal(4, clipboard.OpenAttempts);
    }

    [Fact]
    public async Task GivesUpQuietlyWhenClipboardStaysBusy()
    {
        var w = Listener();
        clipboard.Copy(new() { [ClipboardFilter.Png] = Png });
        clipboard.BusyFor = 1000;
        await w.HandleChangeAsync();
        Assert.Empty(seen);
        clipboard.BusyFor = 0;
        clipboard.Copy(new() { [ClipboardFilter.Png] = ImageFixtures.Encode(ImageFixtures.Blocks(seed: 2), "png") });
        await w.HandleChangeAsync();
        Assert.Single(seen);
    }

    [Fact]
    public async Task EmptyImageDataIsIgnored()
    {
        var w = Listener();
        clipboard.Copy(new() { [ClipboardFilter.Png] = [] });
        await w.HandleChangeAsync();
        Assert.Empty(seen);
    }

    [Fact]
    public void MarkedAsSelf()
    {
        var w = Listener();
        var writer = new ClipboardWriter(clipboard, w);
        writer.WriteText("hello");
        Assert.NotNull(clipboard.Get(ClipboardFilter.SelfMarker));
        Assert.Equal("hello\0", System.Text.Encoding.Unicode.GetString(clipboard.Get(ClipboardWriter.UnicodeText)!));
        writer.WritePng(Png);
        Assert.Equal(Png, clipboard.Get(ClipboardFilter.Png));
        Assert.NotNull(clipboard.Get(ClipboardFilter.DibV5));
        Assert.NotNull(clipboard.Get(ClipboardFilter.SelfMarker));
    }

    [Fact]
    public void WrittenDibRoundTripsToTheSamePixels()
    {
        var dib = WicImageNormalizer.PngToDib(Png)!;
        Assert.Equal(ImageFixtures.Pixels(Png), ImageFixtures.Pixels(WicImageNormalizer.DibToPng(dib)!));
    }

    /// <summary>Uses the real clipboard, so it runs only when asked: set CAPTURE_REAL_CLIPBOARD=1.</summary>
    [Fact]
    public async Task RealClipboardRoundTrip()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("CAPTURE_REAL_CLIPBOARD") == "1", "set CAPTURE_REAL_CLIPBOARD=1 to use the real clipboard");
        var real = new Win32Clipboard();
        var images = new List<CopiedImage>();
        var w = new ClipboardListener(real, new FixedContext(null), () => [], TimeSpan.FromMilliseconds(30));
        w.ImageCopied += images.Add;
        await w.HandleChangeAsync();
        var writer = new ClipboardWriter(real, w);

        writer.WritePng(Png);
        await w.HandleChangeAsync();
        Assert.Empty(images);   // own write
        Assert.True(real.TryOpen());
        try
        {
            var formats = real.Formats();
            Assert.Contains(ClipboardFilter.Png, formats);
            Assert.Contains(ClipboardFilter.DibV5, formats);
            Assert.Contains(ClipboardFilter.SelfMarker, formats);
            Assert.Equal(Png, real.Read(ClipboardFilter.Png));
        }
        finally { real.Close(); }

        // As another app would: PNG only, no marker.
        real.Write([(ClipboardFilter.Png, Png)]);
        await w.HandleChangeAsync();
        Assert.Equal(Png, Assert.Single(images).Data);
        writer.WriteText("");
    }
}
