using Capture.App.Platform;

namespace Capture.App.Tests;

public sealed class FakeSharedData : ISharedData
{
    public List<(string Name, byte[] Bytes)> Files { get; } = [];
    public byte[]? Bitmap { get; init; }
    public Action? OnCompleted { get; init; }
    public bool Completed;

    public Task<IReadOnlyList<SharedFile>> FilesAsync() =>
        Task.FromResult<IReadOnlyList<SharedFile>>([.. Files.Select(f => new SharedFile(f.Name, () => Task.FromResult<Stream>(new MemoryStream(f.Bytes))))]);

    public Task<Stream?> BitmapAsync() => Task.FromResult<Stream?>(Bitmap is null ? null : new MemoryStream(Bitmap));

    public void ReportCompleted()
    {
        OnCompleted?.Invoke();
        Completed = true;
    }
}
