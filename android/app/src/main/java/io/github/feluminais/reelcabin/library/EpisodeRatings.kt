package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.EpisodeDetails
import io.github.feluminais.reelcabin.net.EpisodeRow
import io.github.feluminais.reelcabin.net.RatingSource
import io.github.feluminais.reelcabin.net.SeasonDetails
import io.github.feluminais.reelcabin.net.SeasonRatingsIssue
import io.github.feluminais.reelcabin.net.SeasonView
import java.math.BigDecimal
import java.math.RoundingMode
import java.time.LocalDate
import java.time.format.DateTimeParseException

/** Whose ratings the cells show. [Auto]: the source the owner put first, with gaps filled from the other. */
public enum class RatingsFrom { Auto, Imdb, Tmdb }

/** Why a cell has no rating. */
public sealed interface NoRating {
    /** Still to be released. */
    public data class Airs(val date: LocalDate) : NoRating

    public data object Loading : NoRating

    public data object SeasonFailed : NoRating

    public data object ImdbFailed : NoRating

    public data object RefreshFailed : NoRating

    /** The source of the ratings doesn't list the episode. */
    public data object NotListed : NoRating

    /** Rated, but not by the source picked. */
    public data class NoneFrom(val source: RatingSource) : NoRating

    public data object Unrated : NoRating
}

public data class EpisodeRating(val value: Double, val source: RatingSource, val votes: Int)

/**
 * One cell. [shown] is the rating in it, and [none] says why there is none. [filled]: it is the other source's, as the
 * first has none. [ratings] are all there are, the first source's leading.
 */
public data class RatedEpisode(
    val episode: EpisodeRow,
    val shown: EpisodeRating? = null,
    val none: NoRating? = null,
    val filled: Boolean = false,
    val ratings: List<EpisodeRating> = emptyList(),
    val overview: String? = null,
) {
    /** The rating as drawn, to one decimal, which its color follows too. */
    val rounded: Double?
        get() = shown?.let { BigDecimal.valueOf(it.value).setScale(1, RoundingMode.HALF_UP).toDouble() }
}

/** What is known of a season: its answer, or that none came. Neither while it wasn't asked for or is on its way. */
public class SeasonAnswer(public val details: SeasonDetails? = null, public val failed: Boolean = false)

/**
 * The cells of [season]. The library lists the episodes and [answer] rates them.
 *
 * Keep in step with EpisodeGraphViewModel.cs: which rating a cell shows and what it says without one.
 *
 * @param lead the source Auto shows first, null when no episode has told.
 */
public fun ratedEpisodes(
    season: SeasonView,
    answer: SeasonAnswer?,
    from: RatingsFrom,
    lead: RatingSource?,
    today: LocalDate,
): List<RatedEpisode> {
    val details = answer?.details?.episodes.orEmpty().associateBy { it.number }
    return season.episodes.sortedBy { it.number }.map { episode ->
        val online = details[episode.number]
        val ratings = online?.ratings().orEmpty()
        val shown = when (from) {
            RatingsFrom.Auto -> ratings.firstOrNull()
            RatingsFrom.Imdb -> ratings.firstOrNull { it.source == RatingSource.Imdb }
            RatingsFrom.Tmdb -> ratings.firstOrNull { it.source == RatingSource.Tmdb }
        }
        RatedEpisode(
            episode,
            shown,
            none = if (shown == null) reason(episode, online, answer, from, ratings, today) else null,
            filled = from == RatingsFrom.Auto && shown != null && lead != null && shown.source != lead,
            ratings = ratings,
            overview = online?.overview?.takeIf { it.isNotBlank() },
        )
    }
}

/** The source the server puts first, which an episode both sources rated tells. Null while none has. */
public fun leadOf(seasons: Collection<SeasonDetails>): RatingSource? =
    seasons.asSequence().flatMap { it.episodes }.firstOrNull { it.imdbRating != null && it.tmdbRating != null }?.ratingFrom

private fun EpisodeDetails.ratings(): List<EpisodeRating> {
    val both = listOfNotNull(
        tmdbRating?.let { EpisodeRating(it, RatingSource.Tmdb, if (ratingFrom == RatingSource.Imdb) 0 else voteCount) },
        imdbRating?.let { EpisodeRating(it, RatingSource.Imdb, imdbVotes) },
    )
    return both.sortedByDescending { it.source == ratingFrom }
}

private fun reason(
    episode: EpisodeRow,
    online: EpisodeDetails?,
    answer: SeasonAnswer?,
    from: RatingsFrom,
    ratings: List<EpisodeRating>,
    today: LocalDate,
): NoRating {
    val airs = (online?.airDate ?: episode.airDate)?.asDate()?.takeIf { it > today }
    val issue = answer?.details?.ratingsIssue
    return when {
        airs != null -> NoRating.Airs(airs)
        ratings.isNotEmpty() -> NoRating.NoneFrom(if (from == RatingsFrom.Imdb) RatingSource.Imdb else RatingSource.Tmdb)
        answer == null -> NoRating.Loading
        answer.failed -> NoRating.SeasonFailed
        issue == SeasonRatingsIssue.ImdbUnavailable -> NoRating.ImdbFailed
        issue != null -> NoRating.RefreshFailed
        online == null -> NoRating.NotListed
        else -> NoRating.Unrated
    }
}

internal fun String.asDate(): LocalDate? = try {
    LocalDate.parse(this)
} catch (_: DateTimeParseException) {
    null
}
