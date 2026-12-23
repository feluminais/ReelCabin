package io.github.feluminais.reelcabin.library

import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertNull

/** The same words as the desktop's Media info. */
class MediaFactsTest {
    @Test
    fun Sizes() {
        assertEquals(
            listOf("0 B", "512 B", "1.5 KB", "2 KB", "700.0 MB", "4.00 GB"),
            listOf(0L, 512, 1536, 2048, 734_003_200, 4_294_967_296).map(MediaFacts::size),
        )
    }

    @Test
    fun BitRates() {
        assertEquals(listOf("900 bps", "448 kbps", "3.5 Mbps"), listOf(900L, 448_000, 3_500_000).map(MediaFacts::bitRate))
    }

    @Test
    fun Durations() {
        assertEquals(listOf("1 min", "59 min", "2 h", "2 h 50 min"), listOf(5.0, 3540.0, 7200.0, 10_200.5).map(MediaFacts::duration))
    }

    @Test
    fun FrameRates() {
        assertEquals(listOf("23.98 fps", "25 fps"), listOf(23.976, 25.0).map(MediaFacts::frameRate))
    }

    @Test
    fun Channels() {
        assertEquals(listOf("Mono", "Stereo", "5.1", "7.1", "4 ch"), listOf(1, 2, 6, 8, 4).map { MediaFacts.channels(it, null) })
        assertEquals("quad", MediaFacts.channels(null, "quad"))
        assertNull(MediaFacts.channels(null, " "))
    }
}
