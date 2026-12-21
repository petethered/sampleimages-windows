namespace Capture.Core.Tests;

public sealed class FakeWriter : Capture.Core.Clipboard.IClipboardWriter
{
    public string? Text { get; private set; }
    public byte[]? Png { get; private set; }
    /// <summary>Another app holds the clipboard: writes fail.</summary>
    public bool Fail { get; set; }
    /// <summary>Successful clipboard writes so far.</summary>
    public int Writes { get; private set; }
    public bool WriteText(string text) { if (Fail) return false; Text = text; Png = null; Writes++; return true; }
    public bool WritePng(byte[] png) { if (Fail) return false; Png = png; Text = null; return true; }
    /// <summary>Something the user copied in another app.</summary>
    public void UserCopied(string text) => Text = text;
}
