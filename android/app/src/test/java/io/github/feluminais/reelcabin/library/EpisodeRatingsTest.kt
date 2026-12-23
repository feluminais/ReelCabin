package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.EpisodeDetails
import io.github.feluminais.reelcabin.net.EpisodeRow
import io.github.feluminais.reelcabin.net.RatingSource
import io.github.feluminais.reelcabin.net.SeasonDetails
import io.github.feluminais.reelcabin.net.SeasonRatingsIssue
import io.github.feluminais.reelcabin.net.SeasonView
import org.junit.Test
import java.time.LocalDate
import kotlin.test.assertEquals
import kotlin.test.assertNull

/** What each cell of the episode ratings shows, by the same rules as the desktop's graph. */
class EpisodeRatingsTest {
    private val today = LocalDate.of(2026, 12, 23)

    @Test
    fun Auto_ShowsTheFirstSource_AndFillsGapsFromTheOther() {
        val cells = cells(
            RatingsFrom.Auto,
            rated(1, imdb = 8.4, tmdb = 7.9),
            rated(2, imdb = null, tmdb = 7.25),
        )

        assertEquals(listOf(8.4, 7.3), cells.map { it.rounded })
        assertEquals(listOf(false, true), cells.map { it.filled })
        assertEquals(listOf(RatingSource.Imdb, RatingSource.Tmdb), cells.first().ratings.map { it.source })
    }

    @Test
    fun ASourcePicked_ShowsOnlyItsOwn() {
        val cells = cells(RatingsFrom.Imdb, rated(1, imdb = 8.4, tmdb = 7.9), rated(2, imdb = null, tmdb = 7.2))

        assertEquals(listOf(8.4, null), cells.map { it.rounded })
        assertEquals(NoRating.NoneFrom(RatingSource.Imdb), cells.last().none)
        assertEquals(listOf(7.9), cells(RatingsFrom.Tmdb, rated(1, imdb = 8.4, tmdb = 7.9)).map { it.rounded })
    }

    @Test
    fun AnEpisodeStillToCome_SaysWhen() {
        val cell = cells(RatingsFrom.Auto, rated(1, null, null).copy(airDate = "2026-12-24")).single()

        assertEquals(NoRating.Airs(LocalDate.of(2026, 12, 24)), cell.none)
        assertEquals(NoRating.Unrated, cells(RatingsFrom.Auto, rated(1, null, null).copy(airDate = "2026-12-23")).single().none)
    }

    @Test
    fun WithoutARating_TheReasonIsKnown() {
        assertEquals(NoRating.Loading, reason(null))
        assertEquals(NoRating.SeasonFailed, reason(SeasonAnswer(failed = true)))
        assertEquals(NoRating.NotListed, reason(SeasonAnswer(SeasonDetails(1, emptyList()))))
        assertEquals(
            NoRating.ImdbFailed,
            reason(SeasonAnswer(SeasonDetails(1, listOf(rated(1, null, null)), ratingsIssue = SeasonRatingsIssue.ImdbUnavailable))),
        )
        assertEquals(
            NoRating.RefreshFailed,
            reason(SeasonAnswer(SeasonDetails(1, listOf(rated(1, null, null)), ratingsIssue = SeasonRatingsIssue.RefreshFailed))),
        )
    }

    @Test
    fun TheVotes_BelongToTheirSource() {
        val episode = rated(1, imdb = 8.4, tmdb = 7.9).copy(voteCount = 900, imdbVotes = 900)

        assertEquals(
            listOf(EpisodeRating(8.4, RatingSource.Imdb, 900), EpisodeRating(7.9, RatingSource.Tmdb, 0)),
            cells(RatingsFrom.Auto, episode).single().ratings,
        )
    }

    @Test
    fun TheFirstSource_IsToldByAnEpisodeWithBoth() {
        assertNull(leadOf(listOf(SeasonDetails(1, listOf(rated(1, 8.4, null))))))
        assertEquals(RatingSource.Imdb, leadOf(listOf(SeasonDetails(1, listOf(rated(1, null, 7.0), rated(2, 8.4, 7.9))))))
    }

    private fun cells(from: RatingsFrom, vararg episodes: EpisodeDetails): List<RatedEpisode> {
        val details = SeasonDetails(1, episodes.toList())
        return ratedEpisodes(season(episodes.map { it.number }), SeasonAnswer(details), from, RatingSource.Imdb, today)
    }

    private fun reason(answer: SeasonAnswer?) = ratedEpisodes(season(listOf(1)), answer, RatingsFrom.Auto, null, today).single().none

    private fun season(numbers: List<Int>) =
        SeasonView(1, 1, "Season 1", hidden = false, episodes = numbers.map(::row))

    private fun row(number: Int) =
        EpisodeRow(number, 1, number, "Episode $number", hidden = false, watched = false, positionS = 0.0, durationS = 0.0, missing = false)

    // As the server sends them with IMDb first.
    private fun rated(number: Int, imdb: Double?, tmdb: Double?) = EpisodeDetails(
        1,
        number,
        "Episode $number",
        rating = imdb ?: tmdb,
        imdbRating = imdb,
        tmdbRating = tmdb,
        ratingFrom = if (imdb != null) RatingSource.Imdb else RatingSource.Tmdb.takeIf { tmdb != null },
    )
}
