using Capture.App.Platform;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using Windows.ApplicationModel.DataTransfer;
using Windows.ApplicationModel.DataTransfer.ShareTarget;
using Windows.Storage;

namespace Capture.Share;

/// <summary>The Share window started this process: Windows passes a live <see cref="ShareOperation"/>.</summary>
public static class ShareActivation
{
    /// <summary>The share, when this launch is one; null for a normal start or a build without package identity.</summary>
    public static ISharedData? Current()
    {
        try
        {
            return AppInstance.GetActivatedEventArgs() is ShareTargetActivatedEventArgs share ? new ShareOperationData(share.ShareOperation) : null;
        }
        catch (Exception e) when (e is InvalidOperationException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    sealed class ShareOperationData(ShareOperation operation) : ISharedData
    {
        public async Task<IReadOnlyList<SharedFile>> FilesAsync()
        {
            if (!operation.Data.Contains(StandardDataFormats.StorageItems)) return [];
            var items = await operation.Data.GetStorageItemsAsync();
            return [.. items.OfType<StorageFile>().Select(f => new SharedFile(f.Name, async () => (await f.OpenReadAsync()).AsStreamForRead()))];
        }

        public async Task<Stream?> BitmapAsync()
        {
            if (!operation.Data.Contains(StandardDataFormats.Bitmap)) return null;
            var reference = await operation.Data.GetBitmapAsync();
            return (await reference.OpenReadAsync()).AsStreamForRead();
        }

        public void ReportCompleted() => operation.ReportCompleted();
    }
}
