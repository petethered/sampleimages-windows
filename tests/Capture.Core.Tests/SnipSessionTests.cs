using Capture.Core.Hotkey;
using Microsoft.Extensions.Time.Testing;

namespace Capture.Core.Tests;

public class SnipSessionTests
{
    readonly FakeTimeProvider clock = new(DateTimeOffset.FromUnixTimeSeconds(1_797_000_000));

    [Fact]
    public void ArmedSessionClaimsOnce()
    {
        var s = new SnipSession(clock);
        Assert.False(s.TryClaim());
        s.Arm();
        Assert.True(s.Armed);
        Assert.True(s.TryClaim());
        Assert.False(s.TryClaim());
        Assert.False(s.Armed);
    }

    [Fact]
    public void ExpiredSessionClaimsNothing()
    {
        // The user pressed Esc in Snipping Tool: a copy a minute later is an ordinary clipboard capture.
        var s = new SnipSession(clock);
        s.Arm();
        clock.Advance(SnipSession.Window + TimeSpan.FromSeconds(1));
        Assert.False(s.Armed);
        Assert.False(s.TryClaim());
        Assert.Equal(TimeSpan.FromSeconds(60), SnipSession.Window);
    }

    [Fact]
    public void CancelDisarms()
    {
        var s = new SnipSession(clock);
        s.Arm();
        s.Cancel();
        Assert.False(s.TryClaim());
    }

    [Fact]
    public void ArmingAgainRestartsTheWindow()
    {
        var s = new SnipSession(clock);
        s.Arm();
        clock.Advance(TimeSpan.FromSeconds(50));
        s.Arm();
        clock.Advance(TimeSpan.FromSeconds(50));
        Assert.True(s.TryClaim());
    }
}
