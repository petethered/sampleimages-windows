namespace Capture.Core.Clipboard;

/// <summary>The app's clipboard writes. Each is marked as the app's own, so the listener skips it.</summary>
public interface IClipboardWriter
{
    /// <summary>False when the clipboard couldn't be written (another app held it).</summary>
    bool WriteText(string text);
    bool WritePng(byte[] png);
}
