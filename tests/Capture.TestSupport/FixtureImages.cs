namespace Capture.Core.Tests;

public static class FixtureImages
{
    /// <summary>A fixture "image" for <see cref="FakeNormalizer"/>: same hash = same pixels.</summary>
    public static byte[] Image(string hash, string variant = "png", int w = 10, int h = 10) =>
        System.Text.Encoding.UTF8.GetBytes($"{hash}|{w}x{h}|{variant}");
}
