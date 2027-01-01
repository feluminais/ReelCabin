package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTextClearance
import androidx.compose.ui.test.performTextInput
import androidx.compose.ui.test.performTextReplacement
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.SearchViewModel
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals
import kotlin.time.Duration

// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class SearchScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val test = TestLibrary(TestScope(UnconfinedTestDispatcher()))
    private val store = ViewModelStore()
    private val opened = mutableListOf<Int>()
    private val browsed = mutableListOf<String>()
    private var backs = 0

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun Typing_ListsTheHits_ThatOpenTheirTitle() {
        test.routes.on(SEARCH) { json("[${cardJson(41, "Dune", 2021)},${cardJson(42, "Dune Part Two", 2024)}]") }
        show()

        compose.onNode(hasSetTextAction()).performTextInput("dune")

        compose.waitForText("Dune Part Two")
        compose.onNodeWithText("2024").assertExists()
        assertEquals("dune", test.routes.last(SEARCH).requestUrl?.queryParameter("q"))
        compose.onNodeWithText("Dune Part Two").performClick()
        assertEquals(listOf(42), opened)
    }

    @Test
    fun PeopleAndGenres_OpenTheirPages() {
        test.routes.on("titles") { json("[${cardJson(41, "Dune")}]") }.on("titles") { json("[]") }
            .on(SEARCH) { json("[]") }
        show()

        compose.onNode(hasSetTextAction()).performTextInput("pacino")
        compose.waitForText("Al Pacino")
        compose.onNodeWithText("Al Pacino").performClick()
        compose.onNode(hasSetTextAction()).performTextReplacement("crime")
        compose.waitForText("Crime")
        compose.onNodeWithText("Crime").performClick()

        assertEquals(listOf("1158 Al Pacino", "Crime"), browsed)
    }

    @Test
    fun NoMatches_SaysSo() {
        test.routes.on(SEARCH) { json("[]") }
            .on("search") { json("""{"library":[],"online":[],"state":0}""") }
        show()

        compose.onNode(hasSetTextAction()).performTextInput("zzz")

        compose.waitForText(text(R.string.library_no_matches))
    }

    @Test
    fun NothingHere_AndNoAnswerOnline_SaysTheOnlineSearchFailed() {
        test.routes.on(SEARCH) { json("[]") }
            .on("search") { MockResponse().setResponseCode(SERVER_ERROR) }
        show()

        compose.onNode(hasSetTextAction()).performTextInput("zzz")

        compose.waitForText(text(R.string.search_online_failed))
    }

    @Test
    fun FailedSearch_SaysSo() {
        test.routes.on(SEARCH) { MockResponse().setResponseCode(SERVER_ERROR) }
        show()

        compose.onNode(hasSetTextAction()).performTextInput("dune")

        compose.waitForText(text(R.string.library_search_failed))
        compose.onNodeWithText(text(R.string.library_no_matches)).assertDoesNotExist()
    }

    @Test
    fun ClearingTheText_TakesTheHitsAway() {
        test.routes.on(SEARCH) { json("[${cardJson(41, "Dune")}]") }
        show()
        compose.onNode(hasSetTextAction()).performTextInput("dune")
        compose.waitForText("Dune")

        compose.onNode(hasSetTextAction()).performTextClearance()

        // The online titles are still on their way, so the screen can settle a moment later.
        compose.waitFor { compose.onAllNodes(hasText("Dune")).fetchSemanticsNodes().isEmpty() }
        compose.onNodeWithText(text(R.string.library_no_matches)).assertDoesNotExist()
        compose.onNode(spinner).assertDoesNotExist()
    }

    @Test
    fun Back_LeavesThePage() {
        show()

        compose.onNodeWithContentDescription(text(R.string.library_back)).performClick()

        assertEquals(1, backs)
    }

    @Test
    fun ADirectorAndYears_BecomeChips_ThatLeadToTheirResults_AndComeOff() {
        test.routes.on("titles") { json("[${cardJson(41, "Heat")}]") }.on("titles") { json("[]") }
        show()

        compose.onNodeWithText(text(R.string.search_director)).performClick()
        compose.onNodeWithText(text(R.string.search_director_hint)).assertExists()
        compose.onNode(hasSetTextAction()).performTextInput("mann")
        compose.waitForText("Michael Mann")
        compose.onNodeWithText("Michael Mann").performClick()
        compose.onNodeWithText(text(R.string.search_years)).performClick()
        compose.onNode(hasSetTextAction()).performTextInput("19901999")
        compose.onNodeWithText("1990–1999").assertExists()
        compose.onNodeWithText(text(R.string.search_filter_add)).performClick()
        compose.onNode(hasSetTextAction()).performTextInput("heat")

        compose.onNodeWithText("Director: Michael Mann · Years: 1990–1999 · heat").assertExists()
        compose.onNodeWithText(text(R.string.search_browse)).performClick()
        assertEquals(listOf("results"), browsed)
        compose.onNodeWithText(text(R.string.search_year)).assertDoesNotExist()

        compose.onNodeWithText("Director: Michael Mann").performClick()
        compose.onNodeWithText("Years: 1990–1999").performClick()
        compose.onNodeWithText(text(R.string.search_browse)).assertDoesNotExist()
        compose.onNodeWithText(text(R.string.search_year)).assertExists()
    }

    @Test
    fun Back_LeavesAFiltersEntryFirst() {
        show()
        compose.onNode(hasSetTextAction()).performTextInput("heat")
        compose.onNodeWithText(text(R.string.search_year)).performClick()
        compose.onNodeWithText("heat").assertDoesNotExist()

        compose.onNodeWithContentDescription(text(R.string.library_back)).performClick()

        compose.onNodeWithText("heat").assertExists()
        assertEquals(0, backs)
    }

    private fun show() {
        val search = store.make { SearchViewModel(test.library, pause = Duration.ZERO) }
        compose.setContent {
            val results by search.results.collectAsStateWithLifecycle()
            ReelCabinTheme {
                SearchScreen(
                    query = search.query,
                    results = results,
                    images = previewImages(),
                    onQueryChange = search::onQueryChanged,
                    onOpen = { opened += it },
                    onBack = { backs++ },
                    onOpenPerson = { id, name -> browsed += "$id $name" },
                    onOpenGenre = { browsed += it },
                    narrowing = SearchNarrowing(
                        search.filters,
                        search.entry,
                        search.entryText,
                        onOpen = search::onEntryOpened,
                        onType = search::onEntryChanged,
                        onAdd = search::onEntryAdded,
                        onPick = search::onDirectorPicked,
                        onClose = search::onEntryClosed,
                        onChange = search::onFiltersChanged,
                        onBrowse = { browsed += "results" },
                    ),
                )
            }
        }
    }

    private companion object {
        const val SEARCH = "search/local"
        const val SERVER_ERROR = 500
    }
}
