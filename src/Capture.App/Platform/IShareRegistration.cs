namespace Capture.App.Platform;

/// <summary>Registers Capture with the Share window, from an installed copy (<see cref="ShareRegistration"/>).</summary>
public interface IShareRegistration
{
    /// <summary>Adds (or refreshes) the share package, with <paramref name="installDir"/> as its external location.</summary>
    Task RegisterAsync(string installDir);
    /// <summary>The registered share package's version, or null when it isn't registered.</summary>
    Version? RegisteredVersion();
    /// <summary>Removes the share package, if it's there.</summary>
    Task RemoveAsync();
}
