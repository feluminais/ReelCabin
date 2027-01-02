package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.UpcomingEpisode
import java.time.LocalDate
import java.time.ZonedDateTime
import java.time.temporal.ChronoUnit
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlin.time.toKotlinDuration

/** A show on Home's Upcoming row. Its next [episode] comes out on [day], [inDays] from now: 0 is today. */
public data class UpcomingShow(
    public val show: TitleCard,
    public val episode: String,
    public val day: LocalDate,
    public val inDays: Int,
)

/** The row as it reads on [today]. Kept from an earlier day, it has lost the days that are over. */
internal fun List<UpcomingEpisode>.asOf(today: LocalDate): List<UpcomingShow> = mapNotNull { item ->
    item.airDate.asDate()?.takeIf { it >= today }?.let { day ->
        UpcomingShow(item.show, item.episodeLabel, day, ChronoUnit.DAYS.between(today, day).toInt())
    }
}

/** How long the day of [now] still lasts, and a second more, so a wait that ends a little early finds the next day. */
internal fun untilTomorrow(now: ZonedDateTime = ZonedDateTime.now()): Duration {
    val midnight = now.toLocalDate().plusDays(1).atStartOfDay(now.zone)
    return java.time.Duration.between(now, midnight).toKotlinDuration() + 1.seconds
}
