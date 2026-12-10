namespace ReelCabin.Core.Party;

/// <summary>
/// The server's time as seen from here: what a reply said, taken as of the middle of its round trip and run on by this
/// PC's timestamps. The fastest round trip so far wins, since it leaves the least room for error. The wall clock is read
/// only before the first sample, so a PC whose clock is hours off, or is changed mid-film, moves nothing after that.
/// </summary>
public sealed class ServerClock(TimeProvider time)
{
    private readonly Lock _gate = new();
    private bool _sampled;
    private long _fastestTrip;
    private long _midStamp;
    private long _serverMs;
    private long _lastTripMs;

    public long LastTripMs => Interlocked.Read(ref _lastTripMs);

    /// <param name="sentStamp">The request left, from <see cref="TimeProvider.GetTimestamp"/>.</param>
    /// <param name="receivedStamp">The reply arrived, from <see cref="TimeProvider.GetTimestamp"/>.</param>
    /// <param name="serverNowMs">The server's time in the reply, in Unix milliseconds.</param>
    public void Sample(long sentStamp, long receivedStamp, long serverNowMs)
    {
        var trip = receivedStamp - sentStamp;
        if (trip < 0)
            return;

        Interlocked.Exchange(ref _lastTripMs, (long)time.GetElapsedTime(sentStamp, receivedStamp).TotalMilliseconds);
        lock (_gate)
        {
            if (_sampled && trip > _fastestTrip)
                return;

            _sampled = true;
            _fastestTrip = trip;
            _midStamp = sentStamp + trip / 2;
            _serverMs = serverNowMs;
        }
    }

    /// <summary>The server's time now, in Unix milliseconds. This PC's own until the first sample.</summary>
    public long NowMs
    {
        get
        {
            lock (_gate)
            {
                return _sampled
                    ? _serverMs + (long)time.GetElapsedTime(_midStamp).TotalMilliseconds
                    : time.GetUtcNow().ToUnixTimeMilliseconds();
            }
        }
    }
}
