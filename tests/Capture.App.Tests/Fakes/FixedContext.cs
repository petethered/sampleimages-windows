using Capture.Core.Inputs;

namespace Capture.App.Tests;

public sealed class FixedContext(FrontApp? app) : IContextReader
{
    public FrontApp? Frontmost() => app;
    public Task<CaptureContext> ReadAsync(FrontApp? a, CancellationToken ct) =>
        Task.FromResult(new CaptureContext(a?.DisplayName, a?.WindowTitle, null));
}
