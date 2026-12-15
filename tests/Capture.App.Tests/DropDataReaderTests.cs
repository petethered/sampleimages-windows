using System.Collections.Specialized;
using System.Text;
using System.Windows;
using Capture.App.Platform;
using Capture.Core.Inputs;

namespace Capture.App.Tests;

public class DropDataReaderTests
{
    static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 1, 2];

    static MemoryStream Unicode(string s) => new(Encoding.Unicode.GetBytes(s + "\0"));

    /// <summary>A FILEGROUPDESCRIPTORW naming one virtual file, as Edge and Chrome put on an image drag.</summary>
    static MemoryStream Descriptor(string name)
    {
        var bytes = new byte[4 + 592];
        BitConverter.GetBytes(1u).CopyTo(bytes, 0);
        Encoding.Unicode.GetBytes(name).CopyTo(bytes, 4 + 72);
        return new MemoryStream(bytes);
    }

    [Fact]
    public void FileDropBecomesFiles() => Sta.Run(() =>
    {
        var data = new DataObject();
        data.SetFileDropList(new StringCollection { @"C:\a\one.png", @"C:\a\two.pdf" });
        Assert.True(DropDataReader.MightAccept(data));
        Assert.Equal([new DropEntry.File(@"C:\a\one.png"), new DropEntry.File(@"C:\a\two.pdf")], DropDataReader.Read(data));
    });

    [Fact]
    public void BrowserImageIsAVirtualFileWithItsAddress() => Sta.Run(() =>
    {
        var data = new DataObject();
        data.SetData("FileGroupDescriptorW", Descriptor("cat.png"));
        data.SetData("FileContents", new MemoryStream(Png));
        data.SetData("UniformResourceLocatorW", Unicode("https://img.example.com/cat.png"));
        Assert.True(DropDataReader.MightAccept(data));
        var entry = Assert.IsType<DropEntry.VirtualFile>(Assert.Single(DropDataReader.Read(data)));
        Assert.Equal("cat.png", entry.Name);
        Assert.Equal(Png, entry.Data);
        Assert.Equal("https://img.example.com/cat.png", entry.SourceUrl);
    });

    [Fact]
    public void PngDataKeepsItsAddress() => Sta.Run(() =>
    {
        var data = new DataObject();
        data.SetData("PNG", new MemoryStream(Png));
        data.SetData("UniformResourceLocatorW", Unicode("https://img.example.com/x.png"));
        var entry = Assert.IsType<DropEntry.ImageData>(Assert.Single(DropDataReader.Read(data)));
        Assert.Equal(Png, entry.Data);
        Assert.Equal("https://img.example.com/x.png", entry.SourceUrl);
    });

    [Fact]
    public void AnAddressAloneIsAnAddress() => Sta.Run(() =>
    {
        var data = new DataObject();
        data.SetData("UniformResourceLocatorW", Unicode("https://img.example.com/dog.jpg"));
        Assert.Equal([new DropEntry.Address("https://img.example.com/dog.jpg")], DropDataReader.Read(data));
    });

    [Fact]
    public void AcceptsByTypeAloneWithoutReading() => Sta.Run(() =>
    {
        var text = new DataObject();
        text.SetText("hello");
        Assert.False(DropDataReader.MightAccept(text));
        Assert.Empty(DropDataReader.Read(text));
    });

    [Fact]
    public void NarrowAddressIsReadAsLatin1() => Sta.Run(() =>
    {
        var data = new DataObject();
        data.SetData("UniformResourceLocator", new MemoryStream([.. "https://img.example.com/caf"u8, 0xE9, 0]));
        Assert.Equal([new DropEntry.Address("https://img.example.com/café")], DropDataReader.Read(data));
    });

    [Fact]
    public void BitmapIsHandedOverUnconverted() => Sta.Run(() =>
    {
        // Converting can take a while: it happens after the drop, off the UI thread.
        var data = new DataObject();
        data.SetData(DataFormats.Dib, new MemoryStream([1, 2, 3]));
        Assert.Equal([1, 2, 3], Assert.IsType<DropEntry.Bitmap>(Assert.Single(DropDataReader.Read(data))).Dib);
    });
}
