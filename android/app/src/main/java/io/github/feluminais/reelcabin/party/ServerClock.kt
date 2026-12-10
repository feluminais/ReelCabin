package io.github.feluminais.reelcabin.party

/**
 * The server's time as seen from here: what a reply said, taken as of the middle of its round trip and run on by the
 * phone's monotonic clock. The fastest round trip so far wins, since it leaves the least room for error. The wall clock
 * is read only before the first sample, so a phone whose clock is off, or is changed mid-film, moves nothing after that.
 *
 * Keep in step with ServerClock.cs: both ends place the room's position by it.
 *
 * @param monotonicMs a clock in milliseconds that only moves forward, for the stamps of [sample].
 * @param wallMs the phone's Unix time in milliseconds.
 */
public class ServerClock(private val monotonicMs: () -> Long, private val wallMs: () -> Long) {
    private val gate = Any()
    private var sampled = false
    private var fastestTripMs = 0L
    private var latestTripMs: Long? = null
    private var midMs = 0L
    private var serverMs = 0L

    /**
     * @param sentMs the request left, by [monotonicMs].
     * @param receivedMs the reply arrived, by [monotonicMs].
     * @param serverNowMs the server's time in the reply, in Unix milliseconds.
     */
    public fun sample(sentMs: Long, receivedMs: Long, serverNowMs: Long) {
        val trip = receivedMs - sentMs
        if (trip < 0) return
        synchronized(gate) {
            latestTripMs = trip
            if (sampled && trip > fastestTripMs) return
            sampled = true
            fastestTripMs = trip
            midMs = sentMs + trip / 2
            serverMs = serverNowMs
        }
    }

    /** Round-trip time of the latest server reply, in milliseconds, or null before the first sample. */
    public val lastTripMs: Long?
        get() = synchronized(gate) { latestTripMs }

    /** The server's time now, in Unix milliseconds. The phone's own until the first sample. */
    public val nowMs: Long
        get() = synchronized(gate) { if (sampled) serverMs + (monotonicMs() - midMs) else wallMs() }
}
