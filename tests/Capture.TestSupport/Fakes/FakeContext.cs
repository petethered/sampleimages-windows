namespace Capture.Core.Tests;

public sealed class FakeContext : Capture.Core.Inputs.IContextReader
{
    public Capture.Core.Inputs.FrontApp? Frontmost() => null;
    public Task<Capture.Core.Inputs.CaptureContext> ReadAsync(Capture.Core.Inputs.FrontApp? app, CancellationToken ct) =>
        Task.FromResult(app is null
            ? new Capture.Core.Inputs.CaptureContext(null, null, null)
            : new Capture.Core.Inputs.CaptureContext(app.DisplayName ?? app.ProcessName, "ssh user@host", null));
}
