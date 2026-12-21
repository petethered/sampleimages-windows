using Capture.Core.Api;
using Capture.Core.Clipboard;
using Capture.Core.Image;
using Capture.Core.Settings;
using Capture.Core.Store;

namespace Capture.Core;

/// <summary>
/// What <see cref="DropBatcher"/>, <see cref="LinkCopier"/> and <see cref="RemoteSync"/> share with the
/// engine. <see cref="CaptureEngine"/> implements it explicitly, so no helper holds the whole engine.
/// </summary>
internal interface IEngineContext
{
    AppSettings Settings { get; }
    LocalStore Store { get; }
    UploadQueue Queue { get; }
    ICaptureApi Api { get; }
    IImageNormalizer Normalizer { get; }
    IClipboardWriter Writer { get; }
    TimeProvider Time { get; }
    bool SignedIn { get; }

    /// <summary>The engine's one lock: it guards the helpers' shared state as well as the engine's.</summary>
    Lock Gate { get; }

    /// <summary>Pixel hashes being ingested right now. Read only under <see cref="Gate"/>.</summary>
    IReadOnlySet<string> InFlight { get; }

    void Announce(string message);
    void RaiseRecordsChanged();
}
