using System.Text;
using System.Windows;
using Capture.Core;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>
/// Reads a WPF drag into Core's neutral drop entries (BEHAVIOR.md §14.2), during the drop itself:
/// Explorer's files, a browser's dragged image (a virtual file: FileGroupDescriptorW + FileContents,
/// with the image's address), PNG or bitmap data, or an address alone. Only the first kind present
/// is used, as on the Mac each item takes its first matching rule.
/// </summary>
public static class DropDataReader
{
    const string FileGroupDescriptor = "FileGroupDescriptorW";
    const string FileContents = "FileContents";
    const string UrlW = "UniformResourceLocatorW";
    const string Url = "UniformResourceLocator";
    const string Png = "PNG";
    /// <summary>FILEDESCRIPTORW: 72 bytes of fields, then cFileName[260] in UTF-16.</summary>
    const int DescriptorSize = 592, NameOffset = 72;

    static readonly string[] Accepted = [DataFormats.FileDrop, FileGroupDescriptor, Png, DataFormats.Dib, UrlW, Url];

    /// <summary>For hovering: the formats only, never the data (reading it makes a browser render the image on every move).</summary>
    public static bool MightAccept(IDataObject data) => data.GetFormats(autoConvert: false).Any(f => Accepted.Contains(f));

    public static IReadOnlyList<DropEntry> Read(IDataObject data)
    {
        try
        {
            if (data.GetData(DataFormats.FileDrop) is string[] paths) return [.. paths.Select(p => new DropEntry.File(p))];
            var address = Address(data);
            if (data.GetDataPresent(FileGroupDescriptor) && VirtualFile(data, address) is { } file) return [file];
            if (Bytes(data, Png) is { Length: > 0 } png) return [new DropEntry.ImageData(png, address)];
            if (Bytes(data, DataFormats.Dib) is { Length: > 0 } dib && WicImageNormalizer.DibToPng(dib) is { Length: > 0 } fromDib)
                return [new DropEntry.ImageData(fromDib, address)];
            return address is null ? [] : [new DropEntry.Address(address)];
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or OutOfMemoryException)
        {
            Log.Warn("drop unreadable: {E}", e);
            return [];
        }
    }

    static DropEntry.VirtualFile? VirtualFile(IDataObject data, string? address)
    {
        if (Bytes(data, FileGroupDescriptor) is not { Length: >= 4 + DescriptorSize } descriptor || BitConverter.ToUInt32(descriptor, 0) < 1) return null;
        var name = Encoding.Unicode.GetString(descriptor, 4 + NameOffset, 520).Split('\0')[0];
        // WPF reads FileContents for the first file only; browsers drag one image at a time.
        return Bytes(data, FileContents) is { Length: > 0 } contents ? new DropEntry.VirtualFile(Path.GetFileName(name), contents, address) : null;
    }

    static string? Address(IDataObject data)
    {
        if (Bytes(data, UrlW) is { Length: > 0 } wide) return Encoding.Unicode.GetString(wide).Split('\0')[0].Trim();
        if (Bytes(data, Url) is { Length: > 0 } narrow) return Encoding.Default.GetString(narrow).Split('\0')[0].Trim();
        return null;
    }

    static byte[]? Bytes(IDataObject data, string format)
    {
        if (!data.GetDataPresent(format, autoConvert: false)) return null;
        return data.GetData(format, autoConvert: false) switch
        {
            MemoryStream ms => ms.ToArray(),
            Stream s => ReadAll(s),
            byte[] b => b,
            string text => Encoding.Unicode.GetBytes(text),
            _ => null,
        };
    }

    static byte[] ReadAll(Stream s)
    {
        using var copy = new MemoryStream();
        s.CopyTo(copy);
        return copy.ToArray();
    }
}
