namespace ReelCabin.Core.Metadata;

/// <summary>
/// What every request to one service has to pass: the wait the service asked for (<see cref="ServicePause"/>) and the
/// app's own allowance (<see cref="ApiBudget"/>). A request that may not be sent fails at once with
/// <see cref="UnavailableReason.RateLimited"/> and the time it may be, so whoever can ask another service does.
/// </summary>
internal sealed class ServiceGate(ApiService service, TimeSpan unnamedWait, ServiceLog log, ApiBudget? budget, TimeProvider? time = null)
{
    private readonly ServicePause _pause = new(unnamedWait, time ?? TimeProvider.System);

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

        log.Allowed();
    }

    /// <inheritdoc cref="ServicePause.Asked"/>
    public TimeSpan? Asked(HttpResponseMessage answer) => _pause.Asked(answer);

    /// <summary>Leaves the service alone for <paramref name="wait"/>, or for the next unnamed wait when it is null.</summary>
    /// <returns>What to throw.</returns>
    public MetadataUnavailableException Pause(TimeSpan? wait = null)
    {
        log.Reached();
        return Limited(_pause.Start(wait ?? _pause.Unnamed()));
    }

    /// <inheritdoc cref="ServicePause.End"/>
    public void Resume() => _pause.End();

    /// <summary>The service answered a request with what was asked for.</summary>
    public void Answered()
    {
        _pause.Answered();
        log.Answered();
    }

    private MetadataUnavailableException Limited(DateTimeOffset? until)
    {
        log.Limited(until);
        return new MetadataUnavailableException(
            UnavailableReason.RateLimited, $"{ProblemText.Name(service)} request limit reached.", until, service);
    }
}
