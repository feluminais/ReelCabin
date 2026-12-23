package io.github.feluminais.reelcabin.ui

import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.EpisodeRating
import io.github.feluminais.reelcabin.library.EpisodeRatingsState
import io.github.feluminais.reelcabin.library.NoRating
import io.github.feluminais.reelcabin.library.RatedEpisode
import io.github.feluminais.reelcabin.library.RatedSeason
import io.github.feluminais.reelcabin.library.RatingsFrom
import io.github.feluminais.reelcabin.library.RatingsProgress
import io.github.feluminais.reelcabin.net.RatingSource
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.time.LocalDate
import kotlin.test.assertEquals

@RunWith(RobolectricTestRunner::class)
class EpisodeRatingsScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val sources = mutableListOf<RatingsFrom>()
    private var retries = 0

    private val target = RatedEpisode(
        previewEpisode(1, 1, "The Target"),
        shown = EpisodeRating(8.44, RatingSource.Imdb, 2140),
        ratings = listOf(EpisodeRating(8.44, RatingSource.Imdb, 2140), EpisodeRating(7.9, RatingSource.Tmdb, 1)),
        overview = "A detail is formed.",
    )
    private val toCome = RatedEpisode(
        previewEpisode(1, 2, "The Detail").copy(airDate = "2027-01-12"),
        none = NoRating.Airs(LocalDate.of(2027, 1, 12)),
    )
    private val state = EpisodeRatingsState(
        "The Wire",
        listOf(RatedSeason(SeasonView(1, 1, "Season 1", hidden = false, episodes = emptyList()), listOf(target, toCome))),
        progress = RatingsProgress.Done(),
    )

    @Test
    fun ACell_OpensWhatIsKnownOfItsEpisode() {
        show(state)

        compose.onNodeWithContentDescription("Episode 1, The Target, 8.4").performClick()

        compose.onNodeWithText("A detail is formed.").assertExists()
        compose.onNodeWithText("IMDb · 2,140 votes").assertExists()
        compose.onNodeWithText("TMDB · 1 vote").assertExists()
    }

    @Test
    fun AnEpisodeToCome_SaysWhen_Once() {
        show(state)

        compose.onNodeWithContentDescription("Episode 2, The Detail, TBR").performClick()

        compose.onNodeWithText("Airs 12 Jan 2027").assertExists()
        compose.onNodeWithText("2027-01-12", substring = true).assertDoesNotExist()
    }

    @Test
    fun TheSources_AreThereOnlyWhenBothRatedSomething() {
        show(state)
        compose.onNodeWithText(text(R.string.title_tmdb)).assertDoesNotExist()
    }

    @Test
    fun ASource_CanBePicked() {
        show(state.copy(canPickSource = true))

        compose.onNodeWithText(text(R.string.title_tmdb)).performClick()

        assertEquals(listOf(RatingsFrom.Tmdb), sources)
    }

    @Test
    fun ASeasonThatFailed_CanBeRetried() {
        show(state.copy(progress = RatingsProgress.Done(failed = 1)))

        compose.onNodeWithText("1 season didn't load").assertExists()
        compose.onNodeWithText(text(R.string.library_retry)).performClick()

        assertEquals(1, retries)
    }

    private fun show(state: EpisodeRatingsState) {
        compose.setContent {
            ReelCabinTheme {
                EpisodeRatingsScreen(state, onSourcePick = { sources += it }, onSeasonPick = {}, onRetry = { retries++ }, onBack = {})
            }
        }
    }
}
