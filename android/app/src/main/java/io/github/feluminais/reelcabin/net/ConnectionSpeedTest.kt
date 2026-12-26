package io.github.feluminais.reelcabin.net

import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import okio.Buffer
import okio.Source
import java.io.InterruptedIOException
import java.util.concurrent.TimeUnit
import kotlin.math.max
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.nanoseconds

/**
 * [bitsPerSecond] is what the connection carries now, beside anything else that uses it. [delayMs] is how long the server
 * took to begin its answer.
 */
public data class ConnectionSpeed(val bitsPerSecond: Long, val delayMs: Long)

/** What is known of the connection to the server, and a test for the rest. */
public interface ConnectionTest {
    /** The last measurement, or null when there is none, it is over five minutes old or the phone changed networks since. */
    public suspend fun latest(): ConnectionSpeed?

    /** Whether the server is on a network this phone is on, which carries any film. */
    public suspend fun isNearby(): Boolean

    /**
     * @return null when the server has no test: it is older, or has no addon for it.
     * @throws ApiException the server refused: too many tests in a minute. The rest as [Api.get].
     */
    public suspend fun measure(): ConnectionSpeed?
}

/**
 * Measures the connection to the server when someone asks, and never by itself. A slow connection costs about 1.5 s of
 * its data, and a fast one 8 MB. Cancelling ends it at once.
 *
 * Keep in step with ConnectionSpeedTest.cs: how much is read, what is left out and how long a result counts.
 *
 * @param nanoTime a clock in nanoseconds that only moves forward, deep sleep included.
 * @param networks this phone's addresses. Asked off the main thread.
 */
public class ConnectionSpeedTest(
    private val api: Api,
    private val nanoTime: () -> Long,
    private val networks: () -> Set<LocalAddress> = LocalNetworks::addresses,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) : ConnectionTest {
    private class Measured(val speed: ConnectionSpeed, val atNanos: Long, val networks: Set<LocalAddress>)

    private val one = Mutex()

    @Volatile
    private var last: Measured? = null

    override suspend fun latest(): ConnectionSpeed? {
        val last = last?.takeIf { (nanoTime() - it.atNanos).nanoseconds < FRESH } ?: return null
        return last.speed.takeIf { withContext(io) { networks() } == last.networks }
    }

    override suspend fun isNearby(): Boolean = withContext(io) {
        api.serverAddress?.let { LocalNetworks.isNearby(it, networks()) } == true
    }

    override suspend fun measure(): ConnectionSpeed? = one.withLock {
        val on = withContext(io) { networks() }
        val asked = nanoTime()
        val speed = try {
            api.readStream("speedtest?bytes=$MOST_BYTES") { body ->
                val delayMs = (nanoTime() - asked).nanoseconds.inWholeMilliseconds
                ConnectionSpeed(bitsPerSecondOf(body, nanoTime), delayMs)
            }
        } catch (e: ApiException) {
            if (e.code == ApiErrorCode.NotFound) return null
            throw e
        }
        last = Measured(speed, nanoTime(), on)
        speed
    }

    internal companion object {
        const val MOST_BYTES = 8L * 1024 * 1024

        // A connection starts slowly whatever it can carry.
        const val WARM_UP_BYTES = 256L * 1024
        const val LONGEST_MS = 1_500L
        private const val CHUNK_BYTES = 64L * 1024
        private const val BITS = 8
        private const val NANOS_PER_S = 1_000_000_000.0
        private const val SHORTEST_NANOS = 1_000_000L
        private val FRESH = 5.minutes

        /** What [body] brings in a second. One too slow to warm up is counted whole. */
        fun bitsPerSecondOf(body: Source, nanoTime: () -> Long): Long {
            val started = nanoTime()
            val read = Buffer()
            var total = 0L
            var warm = 0L
            var warmAt = started
            body.timeout().deadline(LONGEST_MS, TimeUnit.MILLISECONDS)
            try {
                while (total < MOST_BYTES) {
                    val count = body.read(read, CHUNK_BYTES)
                    if (count < 0) break
                    read.clear()
                    total += count
                    if (warm == 0L && total >= WARM_UP_BYTES) {
                        warm = total
                        warmAt = nanoTime()
                    }
                }
            } catch (_: InterruptedIOException) {
                // Long enough.
            }
            val (bytes, since) = if (warm in 1..<total) total - warm to warmAt else total to started
            return (bytes * BITS * NANOS_PER_S / max(nanoTime() - since, SHORTEST_NANOS)).toLong()
        }
    }
}
