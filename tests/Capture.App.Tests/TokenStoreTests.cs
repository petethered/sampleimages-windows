using Capture.App.Platform;

namespace Capture.App.Tests;

public sealed class TokenStoreTests : IDisposable
{
    // A test target, so the real sign-in (com.meezer.capturesampleimages) is never touched.
    readonly CredentialTokenStore store = new($"com.meezer.capturesampleimages.test.{Guid.NewGuid():N}");
    public void Dispose() => store.Delete();

    [Fact]
    public void CredentialManagerRoundTrip()
    {
        Assert.Null(store.Read());
        store.Save("token-1");
        Assert.Equal("token-1", store.Read());
        store.Save("token-2");
        Assert.Equal("token-2", store.Read());
        store.Delete();
        Assert.Null(store.Read());
    }

    [Fact]
    public void DeletingNothingIsQuiet() => store.Delete();

    [Fact]
    public void UsesThePackageIdAsTargetByDefault() =>
        Assert.Equal("com.meezer.capturesampleimages", new CredentialTokenStore().Target);
}
