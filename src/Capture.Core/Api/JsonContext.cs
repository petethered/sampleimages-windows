using System.Text.Json;
using System.Text.Json.Serialization;

namespace Capture.Core.Api;

/// <summary>Wire types, camelCase, with nulls left out when writing (as the Mac's encoder does).</summary>
[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    RespectNullableAnnotations = true)]
[JsonSerializable(typeof(CaptureMeta))]
[JsonSerializable(typeof(RemoteCapture))]
[JsonSerializable(typeof(List<RemoteCapture>))]
[JsonSerializable(typeof(ApiClient.SignInBody))]
[JsonSerializable(typeof(ApiClient.SignedIn))]
[JsonSerializable(typeof(ApiClient.SharedBody))]
[JsonSerializable(typeof(Account))]
[JsonSerializable(typeof(Realtime.RealtimeToken))]
internal partial class ApiJson : JsonSerializerContext;
