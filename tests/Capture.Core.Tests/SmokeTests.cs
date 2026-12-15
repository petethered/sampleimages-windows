namespace Capture.Core.Tests;

public class SmokeTests
{
    [Fact]
    public void CoreAssemblyLoads() => Assert.NotNull(typeof(Capture.Core.Log).Assembly);
}
