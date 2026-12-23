package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.library.EpisodeRating
import io.github.feluminais.reelcabin.library.EpisodeRatingsState
import io.github.feluminais.reelcabin.library.NoRating
import io.github.feluminais.reelcabin.library.RatedEpisode
import io.github.feluminais.reelcabin.library.RatedSeason
import io.github.feluminais.reelcabin.library.RatingsProgress
import io.github.feluminais.reelcabin.net.RatingSource
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import java.time.LocalDate

// The page of a show's episode ratings and the sheet of one. Previews double as the screenshot tests' cases.

@Composable
private fun Ratings(state: EpisodeRatingsState) {
    ReelCabinTheme { EpisodeRatingsScreen(state, onSourcePick = {}, onSeasonPick = {}, onRetry = {}, onBack = {}) }
}

private val firstSeason = season(1, 7.8, 8.1, 8.4, 6.9, 9.1, 8.8, 5.4, 9.5, 9.9, 8.6, 9.3, 9.6, 9.4)
private val secondSeason = season(2, 8.2, 7.4, 6.1, null, null)

private val ratedShow = EpisodeRatingsState(
    name = "The Wire",
    seasons = listOf(firstSeason, secondSeason),
    canPickSource = true,
    filledFrom = RatingSource.Tmdb,
    progress = RatingsProgress.Done(),
)

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun RatingsPreview() {
    Ratings(ratedShow)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun RatingsLoadingPreview() {
    val loading = season(3, null, null, null, null, null, null, none = NoRating.Loading)
    Ratings(ratedShow.copy(seasons = ratedShow.seasons + loading, filledFrom = null, progress = RatingsProgress.Loading(3, 3)))
}

@Preview(showBackground = true, widthDp = 360, heightDp = 640, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun RatingsLargeTextPreview() {
    Ratings(ratedShow.copy(name = PREVIEW_LONG_NAME, progress = RatingsProgress.Done(failed = 1)))
}

/** A long show: one season at a time, under the tabs that pick it. */
@Preview(showBackground = true, widthDp = 390, heightDp = 640)
@Composable
internal fun RatingsLongShowPreview() {
    val seasons = (1..14).map { SeasonView(it, it, "Season $it", hidden = false, episodes = emptyList()) }
    Ratings(ratedShow.copy(seasons = listOf(firstSeason), choices = seasons, season = 1, canPickSource = false, filledFrom = null))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 400)
@Composable
internal fun RatingsErrorPreview() {
    Ratings(EpisodeRatingsState(progress = RatingsProgress.Done(), failedTitle = true))
}

@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun EpisodeDetailsPreview() {
    EpisodeDetailsSample(firstSeason.episodes[8])
}

@Preview(showBackground = true, widthDp = 360, fontScale = 1.3f, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun EpisodeToComePreview() {
    EpisodeDetailsSample(secondSeason.episodes.last())
}

@Composable
private fun EpisodeDetailsSample(episode: RatedEpisode) {
    ReelCabinTheme { Surface(color = MaterialTheme.colorScheme.surfaceContainer) { EpisodeDetailsPanel(episode) } }
}

// Every fourth rating is TMDB's, filling a gap.
private fun season(number: Int, vararg ratings: Double?, none: NoRating = NoRating.Airs(LocalDate.of(2027, 1, 12))): RatedSeason {
    val episodes = ratings.mapIndexed { index, value ->
        val filled = index % 4 == 3
        val rating = value?.let { EpisodeRating(it, if (filled) RatingSource.Tmdb else RatingSource.Imdb, votes = 2_140) }
        RatedEpisode(
            previewEpisode(number, index + 1, "The Detail", watched = index < 3).copy(airDate = "2002-06-09"),
            shown = rating,
            none = none.takeIf { rating == null },
            filled = filled && rating != null,
            ratings = listOfNotNull(rating, rating?.takeIf { !filled }?.copy(value = 8.2, source = RatingSource.Tmdb, votes = 96)),
            overview = "Greggs and McNulty argue over what to do about the case, while the towers get a new boss.",
        )
    }
    return RatedSeason(SeasonView(number, number, "Season $number", hidden = false, episodes = episodes.map { it.episode }), episodes)
}
