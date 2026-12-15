namespace Capture.App.Platform;

/// <summary>Registers Capture with the Share window, from an installed copy (<see cref="ShareRegistration"/>).</summary>
public interface IShareRegistration
{
    /// <summary>Adds (or refreshes) the share package, with <paramref name="installDir"/> as its external location.</summary>
    Task RegisterAsync(string installDir);
    /// <summary>Removes the share package, if it's there.</summary>
    Task RemoveAsync();
}
