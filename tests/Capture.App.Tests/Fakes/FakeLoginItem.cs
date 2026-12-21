using Capture.Core.Startup;

namespace Capture.App.Tests;

public sealed class FakeLoginItem : ILoginItem
{
    public bool Enabled { get; set; }
    /// <summary>Task Manager has it disabled: turning it on doesn't stick.</summary>
    public bool Blocked { get; set; }
    public bool IsEnabled => Enabled;
    public void SetEnabled(bool on) { if (!Blocked) Enabled = on; }
}
