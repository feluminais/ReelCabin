using System.Net;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// How long a service is left alone after it asked for that: with 429, or with a 503 that says until when. The time it
/// names is kept in full. A service that names none gets <paramref name="unnamed"/>, twice as long each time it asks
/// again before it has answered something.
/// </summary>
internal sealed class ServicePause(TimeSpan unnamed, TimeProvider time)
{
    // A broken header must not end the service for good. Starting the app again ends a pause too.
    private static readonly TimeSpan Longest = TimeSpan.FromDays(1);

    // "Now" would send the same request again at once.
    private static readonly TimeSpan Shortest = TimeSpan.FromSeconds(1);

    private static readonly TimeSpan LongestUnnamed = TimeSpan.FromMinutes(10);

    private readonly Lock _gate = new();
    private DateTimeOffset _until;
    private int _unnamedInARow;

    /// <summary>When the service may be asked again. Null when it may be now.</summary>
    public DateTimeOffset? Until
    {
        get
        {
            lock (_gate) return time.GetUtcNow() < _until ? _until : null;
        }
    }

    /// <summary>How long this answer asks to wait, or null when it is an answer. It starts nothing.</summary>
    public TimeSpan? Asked(HttpResponseMessage answer)
    {
        var named = answer.Headers.RetryAfter switch
        {
            { Delta: { } delta } => delta,
            { Date: { } date } => date - time.GetUtcNow(),
            _ => (TimeSpan?)null,
        };
        var asks = answer.StatusCode == HttpStatusCode.TooManyRequests
                   || (answer.StatusCode == HttpStatusCode.ServiceUnavailable && named is not null);
        if (!asks) return null;

        return named is { } wait ? (wait < Shortest ? Shortest : wait > Longest ? Longest : wait) : Unnamed();
    }

    /// <summary>
    /// The next wait for a service that asked for one without saying how long. What is left of the pause while one is on:
    /// requests sent together are refused together, and that is one refusal.
    /// </summary>
    public TimeSpan Unnamed()
    {
        lock (_gate)
        {
            if (Until is { } until) return until - time.GetUtcNow();

            var most = unnamed > LongestUnnamed ? unnamed : LongestUnnamed;
            var wait = unnamed * Math.Pow(2, Math.Min(_unnamedInARow++, 16));
            return wait > most ? most : wait;
        }
    }

    /// <summary>Leaves the service alone for <paramref name="wait"/>, or for the next unnamed wait when it is null.</summary>
    /// <returns>When it ends. A pause that is on is never cut short.</returns>
    public DateTimeOffset Start(TimeSpan? wait = null)
    {
        lock (_gate)
        {
            var until = time.GetUtcNow() + (wait ?? Unnamed());
            return _until = until > _until ? until : _until;
        }
    }

    /// <summary>Starts a pause when this answer asks for one.</summary>
    public bool StartIfAsked(HttpResponseMessage answer)
    {
        lock (_gate)
        {
            if (Asked(answer) is not { } wait) return false;

            Start(wait);
            return true;
        }
    }

    /// <summary>The service answered a request. A pause that is on stays: another request started it.</summary>
    public void Answered()
    {
        lock (_gate) _unnamedInARow = 0;
    }

    /// <summary>Lets the next request through, whatever was asked before.</summary>
    public void End()
    {
        lock (_gate) _until = default;
    }
}
