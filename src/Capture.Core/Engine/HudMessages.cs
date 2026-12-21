namespace Capture.Core;

/// <summary>The HUD's exact strings (BEHAVIOR.md §9).</summary>
public static class HudMessages
{
    public const string LinkCopied = "✓ Link copied";
    public const string ShareCopied = "✓ Share URL copied";
    public const string AiCopied = "✓ Copied for AI paste";
    public const string ImageCopied = "✓ Image copied";
    public const string SnippingToolFailed = "Couldn't open Snipping Tool. Check it's installed, then try again.";
    public const string LinkReady = "Link ready in SampleImages";
    public const string LinksReady = "Links ready in SampleImages";
    public const string UploadFailed = "⚠ Upload failed: retry";
    public const string StillUploading = "Still uploading…";
    public const string StillUploadingLink = "Still uploading: the link will be in SampleImages";
    public const string RefreshFailed = "Couldn't refresh the link: check your connection";
    public const string ShareFailed = "Couldn't share it: check your connection";
    public const string DeletedOnWeb = "This capture was deleted on the web.";
    public const string SignInToCopy = "Sign in again to copy links.";
    public const string SignInForLink = "Sign in to upload: the link will be in SampleImages";
    public const string VerifyForLink = "Verify your email to upload: the link will be in SampleImages";
    public const string DropUploading = "Uploading… the link will be copied when it's done";
    public const string DropUploadingSeveral = "Uploading… the links will be copied when they're done";
    public const string OnlyImages = "Only images can be uploaded";
    public const string DownloadFailed = "Couldn't download that image";
    /// <summary>Not a Mac string: a drop that failed in a way the rules above don't cover.</summary>
    public const string DropFailed = "Couldn't read what was dropped. Try again.";
    /// <summary>Not a Mac string: Windows clipboard writes can fail while another app holds it.</summary>
    public const string CopyFailed = "Couldn't copy: another app is using the clipboard. Try again.";
    public const string SignedOut = "Signed out. Sign in again to upload.";
    /// <summary>Not a Mac string (Sparkle shows its own window): "Check now…" found nothing newer.</summary>
    public const string UpToDate = "SampleImages is up to date.";
    public const string UpdateCheckFailed = "Couldn't check for updates. Try again later.";
    public const string UpdateInstallFailed = "Couldn't install the update. Try again later.";
    public const string Downloading = "Downloading the update. SampleImages restarts when it's ready.";
    public static string UpdateAvailable(string version) => $"SampleImages {version} is available. Click the tray icon to install it.";

    public static string LinksCopied(int n) => n == 1 ? LinkCopied : $"✓ {n} links copied";
}
