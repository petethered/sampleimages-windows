using System.Text;
using Capture.Core;
using Capture.Core.Clipboard;
using Capture.Core.Inputs;

namespace Capture.App.Platform;

/// <summary>
/// The app's clipboard writes (BEHAVIOR.md §3.3). Each adds the private <c>Capture.Own</c> format
/// and tells the listener its sequence number, so the app never captures its own copy.
/// </summary>
public sealed class ClipboardWriter(IClipboardAccess access, ClipboardListener listener) : IClipboardWriter
{
    public const string UnicodeText = "CF_UNICODETEXT";

    public bool WriteText(string text) =>
        Write([(UnicodeText, Encoding.Unicode.GetBytes(text + "\0"))]);

    /// <summary>PNG for apps that read it, and a CF_DIBV5 for the ones that don't.</summary>
    public bool WritePng(byte[] png)
    {
        List<(string, byte[])> items = [(ClipboardFilter.Png, png)];
        if (WicImageNormalizer.PngToDib(png) is { } dib) items.Add((ClipboardFilter.DibV5, dib));
        return Write(items);
    }

    bool Write(List<(string Format, byte[] Data)> items)
    {
        items.Add((ClipboardFilter.SelfMarker, [0]));
        var sequence = access.Write(items);
        if (sequence == 0) { Log.Warn("clipboard write failed"); return false; }
        listener.Ignore(sequence);
        return true;
    }
}
