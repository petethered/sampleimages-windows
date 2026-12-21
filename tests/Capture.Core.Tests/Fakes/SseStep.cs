namespace Capture.Core.Tests;

/// <summary>One scripted SSE connection step: a line to deliver, a clock move, or a dropped line.</summary>
public abstract record SseStep
{
    public sealed record Line(string Text) : SseStep;
    public sealed record Advance(double Seconds) : SseStep;
    public sealed record Fail : SseStep;
}
