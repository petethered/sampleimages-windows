# Capture for Windows, Phase 6 (drops onto the flyout) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Images dropped on the open flyout upload like Mac drops, and their links are copied one per line once they're all up. That covers files from Explorer, images dragged out of a browser, and addresses (fetched under the API's rules).

**Architecture:**
- This ports the Mac's drop pipeline into Capture.Core:
  - `RemoteImageFetcher` (HttpClient, with the connection pinned to the checked IP through `SocketsHttpHandler.ConnectCallback`, as BEHAVIOR §14.4 suggests);
  - `DropLoader` (downloads in drop order);
  - the engine's `IngestDroppedAsync` with drop batches.
- Reading a Windows drag goes in Capture.App behind a neutral snapshot. `DropReader` (Core) turns a list of `DropEntry` into `DropItem`s, and `Platform/DropDataReader` reads the WPF `IDataObject` into those entries (text alone isn't read, as on the Mac).
- Windows has no file promises. Browsers offer virtual files (`FileGroupDescriptorW` + `FileContents`), which are read during the drop, so they become image items at once.

**Tech Stack:** .NET 10, WPF drag and drop, `SocketsHttpHandler.ConnectCallback`, and xUnit v3.

**Spec:** `windows/docs/SPEC.md` item 12, `windows/docs/BEHAVIOR.md` §14, `windows/docs/PORTING.md` (RemoteImageFetcher, DropReader, DropLoader), and the Mac's `DropReaderTests`, `DropLoaderTests`, `DropIngestTests` and `RemoteImageFetcherTests`.

## Global Constraints

- **The fetcher matches BEHAVIOR §14.4 exactly:**
  - address checks;
  - every resolved IP must be public, with the shared vectors;
  - at most 3 redirects, each checked;
  - 10 s in all, no cookies;
  - the header `User-Agent: Capture/1.0 (+https://capture.sampleimages.com)` and `Accept: image/*`;
  - 25 MB;
  - magic-byte image check.
- **Batches:**
  - the deadline is 60 s;
  - the HUD strings are BEHAVIOR §14.3's;
  - links are copied one per line, in drop order, in a single clipboard write.
- **Files:** dropped files are read only, never changed.
- **Hover:** the drop target looks at the offered formats only, never the data.
- **The drag operation** is copy or link, never move.
- **Logging:** never log dropped addresses or file names.

## Review Focus

1. **A page drags an image whose address resolves to 127.0.0.1 or 169.254.169.254.** It's refused, before and after redirects, and the connection is pinned to the checked IP (`RefusesHostsResolvingToPrivateAddresses`, `RedirectToAPrivateAddressIsRefused`).
2. **A drop of a folder, a PDF and an image together.** Only the image uploads, and order is kept (`SkipsPDFsFoldersTextAndOtherSchemes`, `MixedDropKeepsOrder`).
3. **An Edge or Chrome image drag that offers only a virtual file with no extension.** It's judged by its bytes (`VirtualImageWithoutAnExtensionIsKept`).
4. **A drop while signed out.** The HUD says sign in, and nothing is copied later (`DroppedWhileSignedOutSaysSignInAndNeverCopies`).
5. **An Explorer drag hovering over the flyout.** It's accepted by format alone, and the flyout doesn't close while it's in front (`AcceptsByTypeAloneWithoutReading`).

---

### Task 1: RemoteImageFetcher (Core)
- `Inputs/RemoteImageFetcher.cs`:
  - `IRemoteImageFetcher.FetchAsync(Uri, ct) → byte[]`;
  - `RemoteImageFetchException(Failure)`, with the failures Refused, Unreachable, Status, TooLarge and NotImage;
  - `static bool IsPublicIp(string)`;
  - `static bool LooksLikeImage(ReadOnlySpan<byte>)`;
  - the resolver is injectable.
- Tests: port `RemoteImageFetcherTests`. Add:
  - `RedirectToAPrivateAddressIsRefused`
  - `FourthRedirectIsRefused`
  - `Non2xxIsStatus`
  - `OverSizeIsTooLarge`
  - `HtmlIsNotImage`
  - `SendsTheMacHeaders`

### Task 2: DropReader, DropLoader and IngestDroppedAsync (Core)
- `Inputs/Drops.cs`:
  - `DroppedImage(byte[] Data, string? Filename, string? SourceUrl)`;
  - `DropItem` (Image, Remote);
  - `DropSnapshot`, a list of `DropEntry` items: `File(path)`, `ImageData(bytes, sourceUrl)`, `VirtualFile(name, bytes, sourceUrl)` and `Address(text)`;
  - `DropReader.Items(DropSnapshot) → (items, skipped)`, with the Mac's rules;
  - `DropLoader.LoadAsync(items, fetcher) → (images, skipped, failedDownloads)`.
- `CaptureEngine.IngestDroppedAsync(images, skipped, failedDownloads, frontmost)`, with batches settled in `RecordDidChangeAsync` and a deadline timer on TimeProvider. `CaptureSource.Dropped`, and `sourceUrl` becomes `meta.url`.
- Tests: port DropReaderTests (with promises replaced by virtual files), DropLoaderTests (minus the promise timeout) and all of DropIngestTests.

### Task 3: The flyout as a drop target (App)
- `Platform/DropDataReader.cs`: WPF `IDataObject` → `DropSnapshot`. It reads `FileDrop`, `PNG`, `DeviceIndependentBitmap`, `FileGroupDescriptorW` + `FileContents`, `UniformResourceLocatorW` and text. It accepts by the formats present only.
- Flyout: `AllowDrop`, DragOver (shows "Drop here to upload"), and Drop → `AppModel.IngestDropAsync(snapshot)`.
- Tests:
  - `DropDataReaderTests` (a DataObject holding files, PNG, a virtual file, or a URL);
  - `AppModelDropTests`.
- Live check:
  - drop a PNG file from Explorer with a UI Automation drag;
  - drag an image from Edge;
  - delete the test captures afterwards (test@example.com).

### Task 4: Review pass
- Run the reviewers, make one fix pass, update the docs and the tracker, then push.
