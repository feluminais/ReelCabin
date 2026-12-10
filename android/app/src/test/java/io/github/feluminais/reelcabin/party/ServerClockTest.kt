package io.github.feluminais.reelcabin.party

import org.junit.Test
import kotlin.test.assertEquals

class ServerClockTest {
    private var monotonicMs = 5_000L
    private var wallMs = 1_700_000_000_000L
    private val clock = ServerClock(monotonicMs = { monotonicMs }, wallMs = { wallMs })

    @Test
    fun BeforeASample_ItIsThePhonesClock() {
        assertEquals(wallMs, clock.nowMs)
    }

    @Test
    fun KeepsTheFastestSample() {
        val start = monotonicMs

        // 400 ms there and back: the server's time is taken as of the middle, 200 ms in.
        clock.sample(start, start + 400, SERVER_MS)
        monotonicMs += 400
        assertEquals(SERVER_MS + 200, clock.nowMs)

        // 100 ms is faster, so it wins.
        clock.sample(start + 600, start + 700, SERVER_MS + 5_000)

        // 600 ms is slower, whatever it says.
        clock.sample(start + 1_600, start + 2_200, SERVER_MS + 99_000)

        monotonicMs = start + 3_000
        assertEquals(SERVER_MS + 5_000 + 3_000 - 650, clock.nowMs)
    }

    @Test
    fun PhoneClockJump_DoesNotMoveServerTime() {
        clock.sample(monotonicMs, monotonicMs + 100, SERVER_MS)
        monotonicMs += 10_000

        // The phone's clock is set three hours on. The monotonic clock doesn't move, and nor does the server's time.
        wallMs += 3 * 60 * 60 * 1000
        clock.sample(monotonicMs, monotonicMs + 300, SERVER_MS + 10_000)
        monotonicMs += 10_000

        assertEquals(SERVER_MS + 20_000 - 50, clock.nowMs)
    }

    private companion object {
        const val SERVER_MS = 1_800_000_000_000L
    }
}
