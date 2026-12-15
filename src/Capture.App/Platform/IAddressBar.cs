namespace Capture.App.Platform;

/// <summary>Reads a browser window's address bar. Slow, and may block: never call it on the UI thread.</summary>
public interface IAddressBar
{
    /// <summary>The address bar's text, as shown, or null.</summary>
    string? Read(nint window);
}
