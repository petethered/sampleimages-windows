using Capture.Core.Api;

namespace Capture.Core.Tests;

public static class Samples
{
    public static RemoteCapture Remote(string id = "7fKq2ZxN9mWb4RtY", string token = "abc", bool shared = false)
    {
        var share = $"https://capture.sampleimages.com/i/{id}.png";
        var priv = $"{share}?t={token}";
        return new RemoteCapture(id, shared ? share : priv, share, priv, shared, 1_797_273_334);
    }
}
