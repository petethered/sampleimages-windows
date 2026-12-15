namespace Capture.Core.Startup;

/// <summary>Launch at login. Read back from the OS each time: the user can turn it off in Task Manager.</summary>
public interface ILoginItem
{
    bool IsEnabled { get; }
    void SetEnabled(bool on);
}
