namespace Capture.Core.Tests;

/// <summary>The app is called SampleImages wherever a person reads its name (rebrand, API-CHANGES.md item 4).</summary>
public class HudMessagesTests
{
    [Fact]
    public void MessagesNameSampleImages()
    {
        Assert.Equal("Link ready in SampleImages", HudMessages.LinkReady);
        Assert.Equal("Links ready in SampleImages", HudMessages.LinksReady);
        Assert.Equal("Still uploading: the link will be in SampleImages", HudMessages.StillUploadingLink);
        Assert.Equal("Sign in to upload: the link will be in SampleImages", HudMessages.SignInForLink);
        Assert.Equal("Verify your email to upload: the link will be in SampleImages", HudMessages.VerifyForLink);
        Assert.Equal("SampleImages is up to date.", HudMessages.UpToDate);
        Assert.Equal("Downloading the update. SampleImages restarts when it's ready.", HudMessages.Downloading);
        Assert.Equal("SampleImages 2.0.0 is available. Click the tray icon to install it.", HudMessages.UpdateAvailable("2.0.0"));
    }

    [Fact]
    public void NoMessageSaysCapture()
    {
        var texts = typeof(HudMessages).GetFields().Where(f => f.IsLiteral).Select(f => (string)f.GetRawConstantValue()!)
            .Append(HudMessages.UpdateAvailable("1.0.0"));
        // "capture" the word (a capture, Resume capture) is fine; the old product name isn't.
        Assert.DoesNotContain(texts, t => System.Text.RegularExpressions.Regex.IsMatch(t, @"\bCapture\b"));
    }
}
