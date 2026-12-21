namespace Capture.Core.Image;

public interface IImageAnalyzer
{
    Task<ImageAnalysis> AnalyzeAsync(byte[] image, CancellationToken ct);
}
