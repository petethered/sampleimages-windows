namespace Capture.Core.Image;

public sealed record ImageAnalysis(string Ocr, IReadOnlyList<string> Tags)
{
    public static ImageAnalysis Empty { get; } = new("", []);
}
