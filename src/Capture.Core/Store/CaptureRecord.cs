using System.Text.Json.Serialization;
using Capture.Core.Api;

namespace Capture.Core.Store;

/// <summary>Where a capture came from on this PC. Local only, never sent.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<CaptureSource>))]
public enum CaptureSource
{
    [JsonStringEnumMemberName("clipboard")] Clipboard,
    [JsonStringEnumMemberName("folder")] Folder,
    [JsonStringEnumMemberName("hotkey")] Hotkey,
    /// <summary>Made on another device and downloaded over the realtime channel.</summary>
    [JsonStringEnumMemberName("remote")] Remote,
    [JsonStringEnumMemberName("dropped")] Dropped,
}

/// <summary>One capture as this PC keeps it: the local files, the context and the upload state (BEHAVIOR.md §1).</summary>
/// <param name="ImageFile">File name inside the store's <c>images</c> folder.</param>
/// <param name="ThumbFile">File name inside the store's <c>thumbs</c> folder.</param>
/// <param name="RemoteFetchedAt">When <paramref name="Remote"/>'s links were last fetched from the API.</param>
/// <param name="CopyUrlWhenUploadedBy">Hotkey only: copy the link if the upload finishes by this time.</param>
public sealed record CaptureRecord(
    Guid Id,
    DateTimeOffset CreatedAt,
    CaptureKind Kind,
    CaptureSource Source,
    CaptureMeta Meta,
    string PixelHash,
    string ImageFile,
    string ThumbFile,
    string Mime,
    CaptureStatus Status,
    RemoteCapture? Remote = null,
    DateTimeOffset? RemoteFetchedAt = null,
    DateTimeOffset? CopyUrlWhenUploadedBy = null)
{
    [JsonIgnore]
    public bool IsPending => Status.IsPending;
}
