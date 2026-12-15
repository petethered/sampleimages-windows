namespace Capture.Core.Clipboard;

/// <summary>The app's clipboard writes. Each is marked as the app's own, so the listener skips it.</summary>
public interface IClipboardWriter
{
    void WriteText(string text);
    void WritePng(byte[] png);
}
