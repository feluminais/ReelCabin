package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.async
import kotlinx.coroutines.cancelAndJoin
import kotlinx.coroutines.delay
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.TestScope
import okhttp3.mockwebserver.MockResponse
import okio.Buffer
import okio.Source
import okio.Timeout
import org.junit.After
import org.junit.Test
import java.net.InetAddress
import java.util.concurrent.TimeUnit
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds
import kotlin.time.measureTime

class ConnectionSpeedTestTest {
    private val routes = Routes()
    private val server = httpsServer().also { it.dispatcher = routes }
    private val api = testApi(TestScope(), server.address)
    private var nowNanos = 0L
    private var networks = setOf(LocalAddress(InetAddress.getByName("192.168.1.31"), 24))

    @After
    fun stop() {
        server.shutdown()
    }

    @Test
    fun FastConnection_IsMeasuredOverWhatItWasAskedFor() = runBlocking<Unit> {
        routes.on(TEST) { zeros(ConnectionSpeedTest.MOST_BYTES) }

        val speed = assertNotNull(test(System::nanoTime).measure())

        assertTrue(speed.bitsPerSecond > 0)
        assertEquals("bytes=8388608", routes.last(TEST).requestUrl?.query)
    }

    // 256 KB in the first second, then 1 MB a second.
    @Test
    fun TheSlowStart_IsLeftOut() {
        val speed = ConnectionSpeedTest.bitsPerSecondOf(
            source(mapOf(0L to 1.seconds.inWholeNanoseconds), each = 62_500_000) { ConnectionSpeedTest.MOST_BYTES },
            ::nowNanos,
        )

        assertEquals(8L * 1024 * 1024, speed)
    }

    // Under 256 KB in all, so there is nothing after the slow start.
    @Test
    fun TooSlowToWarmUp_IsCountedWhole() {
        val speed = ConnectionSpeedTest.bitsPerSecondOf(source(emptyMap(), each = 500_000_000) { 3L * CHUNK }, ::nowNanos)

        // The end takes a turn too.
        assertEquals(8L * 3 * CHUNK / 2, speed)
    }

    @Test
    fun StalledConnection_EndsAtTheLimit() = runBlocking<Unit> {
        routes.on(TEST) { zeros(ConnectionSpeedTest.MOST_BYTES).throttleBody(CHUNK, STALL_S, TimeUnit.SECONDS) }

        val took = measureTime { assertNotNull(test(System::nanoTime).measure()) }

        assertTrue(took in 1.4.seconds..4.seconds, "$took")
    }

    @Test
    fun Cancelled_EndsAtOnce() = runBlocking<Unit> {
        routes.on(TEST) { zeros(ConnectionSpeedTest.MOST_BYTES).throttleBody(CHUNK, STALL_S, TimeUnit.SECONDS) }
        val test = test(System::nanoTime)
        val measuring = async(Dispatchers.Default) { test.measure() }
        while (routes.count(TEST) == 0) delay(5.milliseconds)

        val took = measureTime { measuring.cancelAndJoin() }

        assertTrue(took < 1.seconds, "$took")
        assertNull(test.latest())
    }

    @Test
    fun ServerWithoutATest_HasNone() = runBlocking<Unit> {
        routes.on(TEST, ::notFound)

        assertNull(test().measure())
        assertNull(test().latest())
    }

    @Test
    fun TooManyTests_SaysSo() = runBlocking<Unit> {
        routes.on(TEST) { MockResponse().setResponseCode(BUSY).setBody("""{"code":"Busy"}""") }

        assertEquals(Outcome.Err(AppError.Api(ApiErrorCode.Busy)), apiCall { test().measure() })
    }

    @Test
    fun Result_CountsForFiveMinutes_OnTheSameNetwork() = runBlocking<Unit> {
        routes.on(TEST) { zeros(CHUNK) }
        val test = test()
        val speed = test.measure()

        nowNanos += 4.minutes.inWholeNanoseconds
        assertEquals(speed, test.latest())

        val home = networks
        networks = setOf(LocalAddress(InetAddress.getByName("10.80.4.7"), 30))
        assertNull(test.latest())

        networks = home
        nowNanos += 1.minutes.inWholeNanoseconds
        assertNull(test.latest())
    }

    @Test
    fun Server_IsNearbyOnThePhonesOwnNetworks() {
        val own = networks + LocalAddress(InetAddress.getByName("fd00:12::31"), 64)
        fun nearby(address: String, on: Set<LocalAddress> = own) = LocalNetworks.isNearby(InetAddress.getByName(address), on)

        assertTrue(nearby("192.168.1.20"))
        assertTrue(nearby("127.0.0.1"))
        assertTrue(nearby("fd00:12::20"))
        assertFalse(nearby("192.168.2.20"))
        assertFalse(nearby("fd00:13::20"))
        assertFalse(nearby("93.184.216.34"))
        // One with no mask would otherwise take the whole internet for its network.
        assertFalse(nearby("93.184.216.34", setOf(LocalAddress(InetAddress.getByName("192.168.1.31"), 0))))
    }

    @Test
    fun ServerAddress_IsWhereItAnswered() = runBlocking<Unit> {
        routes.on("ping", ::ping)
        assertNull(api.serverAddress)
        assertFalse(test().isNearby())

        api.get<PingReply>("ping")

        assertEquals(InetAddress.getByName("127.0.0.1"), api.serverAddress)
        assertTrue(test().isNearby())
    }

    private fun test(nanoTime: () -> Long = ::nowNanos) = ConnectionSpeedTest(api, nanoTime, { networks })

    private fun zeros(bytes: Long) = MockResponse().setBody(Buffer().write(ByteArray(bytes.toInt())))

    /** A body of [length] in chunks. The one that starts at a place in [slow] takes that long, and any other [each]. */
    private fun source(slow: Map<Long, Long>, each: Long, length: () -> Long) = object : Source {
        private var at = 0L

        override fun read(sink: Buffer, byteCount: Long): Long {
            nowNanos += slow[at] ?: each
            if (at >= length()) return -1
            sink.write(ByteArray(CHUNK.toInt()))
            at += CHUNK
            return CHUNK
        }

        override fun timeout(): Timeout = Timeout()

        override fun close() = Unit
    }

    private companion object {
        const val TEST = "speedtest"
        const val CHUNK = 64L * 1024
        const val BUSY = 429

        // Past the test's limit, and short enough for the server to stop after it.
        const val STALL_S = 3L
    }
}
