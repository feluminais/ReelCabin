namespace ReelCabin.Core.Metadata;

public enum UnavailableReason { Offline, NoKey, KeyRejected, ServerError, RateLimited }

/// <summary>Why a metadata source could not answer, for whoever has to say so or wait for it to end.</summary>
/// <param name="Service">The source that could not answer. Null when either would have done (no key at all) or it is unknown.</param>
/// <param name="RetryAt">
/// For <see cref="UnavailableReason.RateLimited"/>: when a request would next be allowed, if known. For work that
/// waits and tries again by itself: when it does.
/// </param>
public sealed record MetadataProblem(UnavailableReason Reason, ApiService? Service = null, DateTimeOffset? RetryAt = null);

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
}

public enum KeyCheckStatus { Valid, InvalidFormat, Rejected, Suspended, Offline, Error }

/// <summary>Outcome of testing an API key against its service.</summary>
public sealed record KeyCheckResult(KeyCheckStatus Status, string? Message = null);
