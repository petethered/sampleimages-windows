namespace Capture.App.Tests;

public class SmokeTests
{
    [Fact]
    public void AppTargetsWindows() => Assert.True(OperatingSystem.IsWindows());
}
