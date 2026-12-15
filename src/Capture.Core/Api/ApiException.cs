namespace Capture.Core.Api;

/// <summary>Everything that can go wrong talking to the API, in the terms the app acts on (API.md §2).</summary>
public enum ApiErrorKind
{
    InvalidLogin,
    Unauthorized,
    EmailNotVerified,
    TooLarge,
    UnsupportedType,
    InvalidField,
    RateLimited,
    /// <summary>Any other 4xx (notFound, missingFile, …), or a 2xx that couldn't be read. Retrying won't help.</summary>
    Rejected,
    Server,
    Network,
}

public sealed class ApiException(ApiErrorKind kind, int? status = null, string? serverMessage = null, int? retryAfter = null)
    : Exception($"API error {kind}" + (status is { } s ? $" ({s})" : ""))
{
    public ApiErrorKind Kind { get; } = kind;
    public int? Status { get; } = status;
    /// <summary>The server's plain-language <c>errorMessage</c> (or the HTTP reason phrase).</summary>
    public string? ServerMessage { get; } = serverMessage;
    /// <summary>Whole seconds from <c>Retry-After</c>; the JSON API never sends it today.</summary>
    public int? RetryAfter { get; } = retryAfter;

    /// <summary>Retrying the same request can never fix it.</summary>
    public bool IsPermanent => Kind is ApiErrorKind.TooLarge or ApiErrorKind.UnsupportedType or ApiErrorKind.InvalidField or ApiErrorKind.Rejected;

    /// <summary>Worth retrying later: the network, the server, or a rate limit.</summary>
    public bool IsTransient => Kind is ApiErrorKind.Network or ApiErrorKind.Server or ApiErrorKind.RateLimited;
}
