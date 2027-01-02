package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.UpcomingEpisode
import io.github.feluminais.reelcabin.net.fixture
import org.junit.Test
import java.time.LocalDate
import java.time.ZoneId
import java.time.ZonedDateTime
import kotlin.test.assertEquals
import kotlin.time.Duration.Companion.hours
import kotlin.time.Duration.Companion.minutes
import kotlin.time.Duration.Companion.seconds

class UpcomingShowTest {
    private val sample = ApiJson.decodeFromString<UpcomingEpisode>(fixture("UpcomingEpisode"))
    private val today = LocalDate.of(2026, 12, 2)

    private fun airs(vararg days: String) = days.map { sample.copy(airDate = it) }

    @Test
    fun TheRow_CountsFromThePhonesDay_AndLeavesOutDaysThatAreOver() {
        val row = airs("2026-12-01", "2026-12-02", "2026-12-16").asOf(today)

        assertEquals(listOf(today to 0, today.plusDays(14) to 14), row.map { it.day to it.inDays })
    }

    @Test
    fun TheNextDay_IsWaitedForAcrossAClockChange() {
        val kyiv = ZoneId.of("Europe/Kyiv")

        assertEquals(30.minutes + 1.seconds, untilTomorrow(ZonedDateTime.of(2026, 12, 2, 23, 30, 0, 0, kyiv)))
        // The clocks go back an hour on this day.
        assertEquals(25.hours + 1.seconds, untilTomorrow(ZonedDateTime.of(2026, 10, 25, 0, 0, 0, 0, kyiv)))
    }
}
