namespace Capture.App.Tests;

public sealed class FakeSnipLauncher : Capture.App.Platform.ISnipLauncher
{
    public bool Opens { get; set; } = true;
    public int Launches { get; private set; }
    public bool Launch() { Launches++; return Opens; }
}
