package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.EpisodeDetails
import io.github.feluminais.reelcabin.net.EpisodeRow
import io.github.feluminais.reelcabin.net.RatingSource
import io.github.feluminais.reelcabin.net.SeasonDetails
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.notFound
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import org.junit.After
import org.junit.Before
import org.junit.Test
import java.time.LocalDate
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class EpisodeRatingsViewModelTest {
    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val viewModels = TestViewModels()

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        viewModels.clear()
        Dispatchers.resetMain()
        libraries.forEach(TestLibrary::close)
    }

    @Test
    fun EverySeasonButTheSpecials_IsRated() = runTest(main) {
        val test = library(show(0 to 2, 1 to 2, 2 to 1))
        test.routes.on(route(1)) { json(rated(1, 2)) }.on(route(2)) { json(rated(2, 1)) }
        val vm = shown(test)

        val state = vm.done()

        assertEquals(listOf(1, 2), state.seasons.map { it.season.number })
        assertEquals(listOf(8.0, 8.0, 8.0), state.seasons.flatMap { season -> season.episodes.map { it.rounded } })
        assertEquals(RatingsProgress.Done(), state.progress)
        assertTrue(state.choices.isEmpty())
        assertEquals(0, test.routes.count(route(0)))
    }

    @Test
    fun ASeasonThatFailed_IsCounted_AndOnlyItIsAskedForAgain() = runTest(main) {
        val test = library(show(1 to 1, 2 to 1))
        test.routes.on(route(1)) { json(rated(1, 1)) }
            .on(route(2)) { MockResponse().setResponseCode(503).setBody("""{"code":"Busy"}""") }
            .on(route(2)) { json(rated(2, 1)) }
        val vm = shown(test)
        assertEquals(RatingsProgress.Done(failed = 1), vm.done().progress)
        assertEquals(NoRating.SeasonFailed, vm.state.value.seasons[1].episodes.single().none)

        vm.onRetry()

        assertEquals(8.0, vm.state.first { it.progress == RatingsProgress.Done() }.seasons[1].episodes.single().rounded)
        assertEquals(1, test.routes.count(route(1)))
    }

    @Test
    fun ALongShow_ShowsAndAsksForOneSeasonAtATime() = runTest(main) {
        val test = library(show(1 to 31, 2 to 1))
        test.routes.on(route(1)) { json(rated(1, 31)) }.on(route(2)) { json(rated(2, 1)) }
        val vm = shown(test)

        val first = vm.done()
        assertEquals(1, first.season)
        assertEquals(listOf(1, 2), first.choices.map { it.number })
        assertEquals(listOf(1), first.seasons.map { it.season.number })
        assertEquals(0, test.routes.count(route(2)))

        vm.onSeasonPicked(2)

        val second = vm.state.first { it.season == 2 && it.progress is RatingsProgress.Done }
        assertEquals(listOf(8.0), second.seasons.single().episodes.map { it.rounded })
    }

    @Test
    fun ALongShow_OpensOnTheSeasonItsPageLists() = runTest(main) {
        val test = library(show(0 to 1, 1 to 31, 2 to 1))
        test.routes.on(route(1)) { json(rated(1, 31)) }.on(route(2)) { json(rated(2, 1)) }

        assertEquals(2, shown(test, season = 2).done().season)
        assertEquals(1, shown(test, season = 0).done().season)
    }

    @Test
    fun OutOfView_NothingMoreIsAsked_UntilThePageIsBack() = runTest(main) {
        val test = library(show(1 to 1, 2 to 1))
        test.routes.on(route(1)) { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }.on(route(1)) { json(rated(1, 1)) }
            .on(route(2)) { json(rated(2, 1)) }
        val vm = shown(test)
        assertEquals(RatingsProgress.Loading(1, 2), vm.state.first { it.progress is RatingsProgress.Loading }.progress)
        eventually { test.routes.count(route(1)) == 1 }

        vm.onHidden()
        assertEquals(0, test.routes.count(route(2)))

        vm.onShown()
        assertEquals(RatingsProgress.Done(), vm.done().progress)
    }

    @Test
    fun TheSource_CanBePicked_OnceBothRatedSomething() = runTest(main) {
        val test = library(show(1 to 2))
        val both = rated(1, 1).episodes.single().copy(imdbRating = 9.0, rating = 9.0, ratingFrom = RatingSource.Imdb)
        test.routes.on(route(1)) { json(SeasonDetails(1, listOf(both, rated(1, 2).episodes.last()))) }
        val vm = shown(test)

        val auto = vm.done()
        assertTrue(auto.canPickSource)
        assertEquals(RatingSource.Tmdb, auto.filledFrom)
        assertEquals(listOf(9.0, 8.0), auto.seasons.single().episodes.map { it.rounded })

        vm.onSourcePicked(RatingsFrom.Tmdb)
        assertEquals(listOf(8.0, 8.0), vm.state.value.seasons.single().episodes.map { it.rounded })
        assertNull(vm.state.value.filledFrom)
    }

    @Test
    fun OneSource_LeavesNothingToPick_AndNoneAtAll_IsSaid() = runTest(main) {
        val test = library(show(1 to 1))
        test.routes.on(route(1)) { json(SeasonDetails(1, listOf(EpisodeDetails(1, 1, "Pilot")))) }

        val state = shown(test).done()

        assertFalse(state.canPickSource)
        assertEquals(RatingsProgress.Done(none = true), state.progress)
    }

    @Test
    fun ATitleThatCannotBeRead_IsReadAgainOnRetry() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("titles/7") { notFound() }.on("titles/7") { json(show(1 to 1)) }.on(route(1)) { json(rated(1, 1)) }
        val vm = shown(test)
        assertTrue(vm.done().failedTitle)

        vm.onRetry()

        assertEquals("The Wire", vm.state.first { it.seasons.isNotEmpty() }.name)
    }

    private suspend fun EpisodeRatingsViewModel.done() = state.first { it.progress is RatingsProgress.Done }

    private fun shown(test: TestLibrary, season: Int = 0) =
        viewModels.add(EpisodeRatingsViewModel(test.library, 7, season) { LocalDate.of(2026, 12, 23) }).also { it.onShown() }

    private fun TestScope.library(title: TitleDetailsView) =
        TestLibrary(this).also(libraries::add).also { it.routes.on("titles/7") { json(title) } }

    private fun route(season: Int) = "online/tv/1438/seasons/$season"

    /** Seasons by number, each with how many episodes it has. */
    private fun show(vararg seasons: Pair<Int, Int>) = TitleDetailsView(
        titleId = 7,
        kind = TitleKind.Show,
        name = "The Wire",
        tmdbId = 1438,
        offline = false,
        hidden = false,
        missing = false,
        seasons = seasons.map { (season, count) ->
            SeasonView(season, season, "Season $season", hidden = false, episodes = (1..count).map { episode(season, it) })
        },
        files = emptyList(),
    )

    private fun episode(season: Int, number: Int) = EpisodeRow(
        season * 100 + number,
        season,
        number,
        "Episode $number",
        hidden = false,
        watched = false,
        positionS = 0.0,
        durationS = 0.0,
        missing = false,
    )

    private fun rated(season: Int, count: Int) = SeasonDetails(
        season,
        (1..count).map { EpisodeDetails(season, it, "Episode $it", rating = 8.0, tmdbRating = 8.0, ratingFrom = RatingSource.Tmdb) },
    )
}
