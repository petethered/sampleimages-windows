namespace Capture.App.Platform;

/// <summary>
/// The raw clipboard, so the listener's logic can be tested on a fake. Every read happens between
/// <see cref="TryOpen"/> and <see cref="Close"/>, on one thread.
/// </summary>
public interface IClipboardAccess
{
    /// <summary>GetClipboardSequenceNumber: bumps on every change.</summary>
    uint SequenceNumber { get; }
    bool TryOpen();
    void Close();
    /// <summary>The formats present, by name ("PNG", "CF_DIBV5", registered names…).</summary>
    IReadOnlySet<string> Formats();
    /// <summary>Paths in CF_HDROP.</summary>
    IReadOnlyList<string> Files();
    byte[]? Read(string format);
    uint? ReadDword(string format);
    /// <summary>The process that owns the clipboard (wrote it last), without ".exe".</summary>
    string? OwnerProcess();
    /// <summary>Replaces the clipboard with these items; returns the new sequence number, or 0 if it couldn't.</summary>
    uint Write(IReadOnlyList<(string Format, byte[] Data)> items);
}
