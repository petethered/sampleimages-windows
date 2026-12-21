namespace Capture.Core.Inputs;

/// <summary>The slow half of a drop: downloads addresses, keeping drop order.</summary>
public static class DropLoader
{
    public static async Task<(IReadOnlyList<DroppedImage> Images, int Skipped, int FailedDownloads)> LoadAsync(
        IReadOnlyList<DropItem> items, IRemoteImageFetcher fetcher, CancellationToken ct = default)
    {
        var images = new List<DroppedImage>();
        int skipped = 0, failed = 0;
        foreach (var item in items)
        {
            switch (item)
            {
                case DropItem.Image image:
                    images.Add(image.Value);
                    break;
                case DropItem.Remote remote:
                    try
                    {
                        var data = await fetcher.FetchAsync(remote.Url, ct);
                        var name = Uri.UnescapeDataString(remote.Url.Segments[^1]).Trim('/');
                        images.Add(new DroppedImage(data, name.Length == 0 ? null : name, remote.Url.AbsoluteUri));
                    }
                    catch (RemoteImageFetchException e) when (e.Failure == RemoteImageFailure.NotImage) { skipped++; }
                    catch (RemoteImageFetchException e)
                    {
                        Log.Info("a drop download failed ({F})", e.Failure);
                        failed++;
                    }
                    catch (Exception e) when (e is not OperationCanceledException)
                    {
                        // One broken item mustn't lose the rest of the drop.
                        Log.Warn("a drop download failed: {E}", e);
                        failed++;
                    }
                    break;
            }
        }
        return (images, skipped, failed);
    }
}
