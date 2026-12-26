package io.github.feluminais.reelcabin.ui.player

import io.github.feluminais.reelcabin.party.ServerClock
import io.github.feluminais.reelcabin.player.PlayerScreenState
import io.github.feluminais.reelcabin.player.PlayerState
import io.github.feluminais.reelcabin.player.chaptersOf
import org.junit.Assert.assertEquals
import org.junit.Assert.assertFalse
import org.junit.Assert.assertNull
import org.junit.Assert.assertTrue
import org.junit.Test

public class SmartSeekTest {
    @Test
    public fun shortVideo_smallSlowDrag_movesReasonableSeconds() {
        var total = 0.0
        var dragged = 0f
        repeat(16) {
            dragged += 5f
            total += smartSeekStepS(dxDp = 5f, dtSeconds = 0.06f, totalDraggedDp = dragged, durationS = 20.0)
        }
        assertEquals(9.6, total, 0.05)
    }

    @Test
    public fun longMovie_smallSlowDrag_staysPreciseNotMinutes() {
        var total = 0.0
        var dragged = 0f
        repeat(8) {
            dragged += 5f
            total += smartSeekStepS(dxDp = 5f, dtSeconds = 0.06f, totalDraggedDp = dragged, durationS = 7200.0)
        }
        assertEquals(4.8, total, 0.05)
    }

    @Test
    public fun longMovie_fastDrag_acceleratesOverSlowDrag() {
        val slow = smartSeekStepS(dxDp = 30f, dtSeconds = 0.4f, totalDraggedDp = 30f, durationS = 7200.0)
        val fast = smartSeekStepS(dxDp = 30f, dtSeconds = 0.05f, totalDraggedDp = 30f, durationS = 7200.0)
        assertTrue("Expected fast ($fast) > slow ($slow)", fast > slow * 3.0)
    }

    @Test
    public fun chapters_parseAndNavigate() {
        val parsed = chaptersOf(
            """[{"title":"Intro","time":0.0},{"title":"Act 1","time":90.0},{"title":"Act 2","time":600.0}]""",
        )
        assertEquals(3, parsed.size)
        assertEquals("Act 1", chapterAt(parsed, 120.0)?.title)
        assertEquals(90.0, previousChapterTimeS(parsed, 100.0))
        assertEquals(0.0, previousChapterTimeS(parsed, 91.5))
        assertEquals(600.0, nextChapterTimeS(parsed, 120.0))
        assertNull(nextChapterTimeS(parsed, 650.0))
    }

    @Test
    public fun earlyNextEpisode_showsWithinLast90Seconds_andHidesInRoom() {
        val state = PlayerScreenState(nextFileId = 42, inRoom = false)
        assertFalse(shouldShowNextEpisode(state, PlayerState(positionS = 100.0, durationS = 1200.0)))
        assertTrue(shouldShowNextEpisode(state, PlayerState(positionS = 1120.0, durationS = 1200.0)))
        assertFalse(shouldShowNextEpisode(state.copy(inRoom = true), PlayerState(positionS = 1150.0, durationS = 1200.0)))
        // A long episode counts as watched well before its end, and nothing is offered for that.
        assertFalse(shouldShowNextEpisode(state, PlayerState(positionS = 5500.0, durationS = 6000.0)))
    }

    @Test
    public fun earlyNextEpisode_startsWithTheCredits_whereTheyAreKnown() {
        val state = PlayerScreenState(nextFileId = 42, creditsStartS = 1000.0)
        assertFalse(shouldShowNextEpisode(state, PlayerState(positionS = 999.0, durationS = 1200.0)))
        assertTrue(shouldShowNextEpisode(state, PlayerState(positionS = 1000.0, durationS = 1200.0)))
        // Short credits: nothing in the 90 seconds before them.
        assertFalse(shouldShowNextEpisode(state.copy(creditsStartS = 1180.0), PlayerState(positionS = 1150.0, durationS = 1200.0)))
        // A film has no next episode.
        assertFalse(shouldShowNextEpisode(state.copy(nextFileId = null), PlayerState(positionS = 1100.0, durationS = 1200.0)))
        // Past the end, as for a file replaced by a shorter one.
        assertTrue(shouldShowNextEpisode(state.copy(creditsStartS = 1500.0), PlayerState(positionS = 1120.0, durationS = 1200.0)))
    }

    @Test
    public fun sleepTimer_countsDownAndExpires() {
        val timer = SleepTimerState()
        timer.select(SleepMode.Minutes(1))
        assertEquals(1, timer.remainingMinutes)
        var expired = false
        repeat(60) { if (timer.tick()) expired = true }
        assertTrue(expired)
        assertEquals(SleepMode.Off, timer.mode)
        assertNull(timer.remainingMinutes)
    }

    @Test
    public fun serverClock_tracksLatestTripEvenWhenSlower() {
        val clock = ServerClock(monotonicMs = { 1000L }, wallMs = { 1000L })
        assertNull(clock.lastTripMs)
        clock.sample(sentMs = 100L, receivedMs = 120L, serverNowMs = 5000L)
        assertEquals(20L, clock.lastTripMs)
        clock.sample(sentMs = 200L, receivedMs = 285L, serverNowMs = 5100L)
        assertEquals(85L, clock.lastTripMs)
    }
}
