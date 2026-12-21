namespace Capture.Core.Tests;

public sealed class FakeAnalyzer : Capture.Core.Image.IImageAnalyzer
{
    public Task<Capture.Core.Image.ImageAnalysis> AnalyzeAsync(byte[] image, CancellationToken ct) =>
        Task.FromResult(new Capture.Core.Image.ImageAnalysis("Error 502", ["terminal"]));
}
