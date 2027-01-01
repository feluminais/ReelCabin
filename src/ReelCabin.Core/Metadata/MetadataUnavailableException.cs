using System.Text.Json.Serialization;

namespace ReelCabin.Core.Metadata;

/// <remarks>The numbers are part of the sharing API, so a new reason goes last.</remarks>
public enum UnavailableReason
{
    Offline,
    NoKey,
    KeyRejected,

    /// <summary>The source answered with an error, or with something unreadable. Asking again later may work.</summary>
    ServerError,
    RateLimited,

    /// <summary>The source answered that it has no such title, season or episode group.</summary>
    NotFound,

    /// <summary>The source would not take the request, and would not take it later either.</summary>
    Refused,
}

/// <summary>Why a metadata source could not answer, for whoever has to say so or wait for it to end.</summary>
/// <param name="Service">The source that could not answer. Null when either would have done (no key at all) or it is unknown.</param>
/// <param name="RetryAt">
/// For <see cref="UnavailableReason.RateLimited"/>: when a request would next be allowed, if known. For work that
/// waits and tries again by itself: when it does.
/// </param>
public sealed record MetadataProblem(UnavailableReason Reason, ApiService? Service = null, DateTimeOffset? RetryAt = null)
{
    /// <summary>True when the failure may be this one title's or season's: the source can still be asked about others.</summary>
    [JsonIgnore]
    public bool IsAboutOneEntry => Reason is UnavailableReason.ServerError or UnavailableReason.NotFound or UnavailableReason.Refused;
}

/// <summary>
/// The metadata source could not answer. Messages never contain the API key or the request URL.
/// </summary>
/// <param name="retryAt">For <see cref="UnavailableReason.RateLimited"/>: when a request would next be allowed, if known.</param>
/// <param name="service">The source that could not answer.</param>
public sealed class MetadataUnavailableException(
    UnavailableReason reason, string? message = null, DateTimeOffset? retryAt = null, ApiService? service = null)
    : Exception(message ?? $"Metadata unavailable: {reason}.")
{
    public UnavailableReason Reason { get; } = reason;

    public DateTimeOffset? RetryAt { get; } = retryAt;

    public ApiService? Service { get; } = service;

    public MetadataProblem Problem => new(Reason, Service, RetryAt);

    /// <inheritdoc cref="MetadataProblem.IsAboutOneEntry"/>
    public bool IsAboutOneEntry => Problem.IsAboutOneEntry;
}

public enum KeyCheckStatus { Valid, InvalidFormat, Rejected, Suspended, Offline, Error }

/// <summary>Outcome of testing an API key against its service.</summary>
public sealed record KeyCheckResult(KeyCheckStatus Status, string? Message = null);
