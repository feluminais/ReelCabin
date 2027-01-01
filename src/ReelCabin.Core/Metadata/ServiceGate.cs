using System.Net;
using ReelCabin.Core.Activity;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// What every request to one service has to pass: the wait the service asked for (<see cref="ServicePause"/>) and the
/// app's own allowance (<see cref="ApiBudget"/>). A request that may not be sent fails at once with
/// <see cref="UnavailableReason.RateLimited"/> and the time it may be, so whoever can ask another service does.
/// </summary>
/// <param name="unnamedWait">How long the service is left alone when it asks for that and does not say how long.</param>
internal sealed class ServiceGate(ApiService service, TimeSpan unnamedWait, ActivityHub hub, ApiBudget? budget, TimeProvider? time = null)
{
    private readonly ServicePause _pause = new(unnamedWait, time ?? TimeProvider.System);

    public ServiceLog Log { get; } = new(hub, service, time);

    /// <exception cref="MetadataUnavailableException">The service is left alone for now.</exception>
    public void ThrowIfPaused()
    {
        if (_pause.Until is { } until) throw Limited(until);
    }

    /// <summary>Counts a request that is about to be sent.</summary>
    /// <exception cref="MetadataUnavailableException">It may not be sent now, and was not counted.</exception>
    public void Take()
    {
        ThrowIfPaused();
        if (budget is not null && !budget.TryTake(service)) throw Limited(budget.NextAvailable(service));

        Log.Allowed();
    }

    /// <inheritdoc cref="ServicePause.Asked"/>
    public TimeSpan? Asked(HttpResponseMessage answer) => _pause.Asked(answer);

    /// <inheritdoc cref="ServicePause.Start"/>
    /// <returns>What to throw.</returns>
    public MetadataUnavailableException Pause(TimeSpan? wait = null)
    {
        Log.Reached();
        return Limited(_pause.Start(wait));
    }

    /// <inheritdoc cref="ServicePause.End"/>
    public void Resume() => _pause.End();

    /// <summary>The service answered a request with what was asked for.</summary>
    public void Answered()
    {
        _pause.Answered();
        Log.Answered();
    }

    /// <summary>Why a request failed that the service answered with this status.</summary>
    public static UnavailableReason ReasonFor(HttpStatusCode status) =>
        (int)status is >= 400 and < 500 && status != HttpStatusCode.RequestTimeout ? UnavailableReason.Refused : UnavailableReason.ServerError;

    private MetadataUnavailableException Limited(DateTimeOffset? until)
    {
        Log.Limited(until);
        return new MetadataUnavailableException(
            UnavailableReason.RateLimited, $"{ProblemText.Name(service)} request limit reached.", until, service);
    }
}
