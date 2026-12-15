namespace Capture.Core.Hotkey;

/// <summary>
/// The hotkey opened Snipping Tool, whose snip arrives through the clipboard: the next copied image
/// within <see cref="Window"/> is that snip, and becomes a hotkey capture (its link is copied once
/// it uploads). A cancelled snip (Esc) leaves nothing to claim, and the session runs out.
/// </summary>
public sealed class SnipSession(TimeProvider time)
{
    /// <summary>Long enough to pick a region or window; short enough that a later copy isn't mistaken for the snip.</summary>
    public static TimeSpan Window { get; } = TimeSpan.FromSeconds(60);

    readonly Lock gate = new();
    DateTimeOffset? until;

    public bool Armed { get { lock (gate) return until is { } u && time.GetUtcNow() <= u; } }

    public void Arm() { lock (gate) until = time.GetUtcNow() + Window; }

    public void Cancel() { lock (gate) until = null; }

    /// <summary>True once for the copied image that ends an armed session.</summary>
    public bool TryClaim()
    {
        lock (gate)
        {
            var armed = until is { } u && time.GetUtcNow() <= u;
            until = null;
            return armed;
        }
    }
}
