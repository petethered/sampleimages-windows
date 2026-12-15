using System.ComponentModel;
using System.Diagnostics;
using Capture.Core;

namespace Capture.App.Platform;

/// <summary>Opens Snipping Tool's capture overlay (decision 4); the snip comes back through the clipboard.</summary>
public interface ISnipLauncher
{
    /// <summary>False when Snipping Tool couldn't be opened (removed, or blocked by policy).</summary>
    bool Launch();
}

public sealed class SnipLauncher : ISnipLauncher
{
    public bool Launch()
    {
        try
        {
            Process.Start(new ProcessStartInfo("ms-screenclip:") { UseShellExecute = true })?.Dispose();
            return true;
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            Log.Warn("Snipping Tool didn't open: {E}", e);
            return false;
        }
    }
}
