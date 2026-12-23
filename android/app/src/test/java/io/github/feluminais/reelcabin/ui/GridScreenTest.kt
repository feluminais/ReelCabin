package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.GridViewModel
import io.github.feluminais.reelcabin.library.MediaKind
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.SocketPolicy
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class GridScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val test = TestLibrary(TestScope(UnconfinedTestDispatcher()))
    private val store = ViewModelStore()
    private val opened = mutableListOf<Int>()

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun BeforeTheServerAnswers_ShowsTheSpinner() {
        test.routes.on("titles") { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }
        show(MediaKind.Movie)

        compose.onNode(spinner).assertExists()
        compose.onNodeWithText(text(R.string.library_no_movies)).assertDoesNotExist()
    }

    @Test
    fun Movies_ListsEveryCard_WithItsYear_AndOpensIt() {
        test.routes.on("titles") { json("[${cardJson(41, "Dune", 2021)},${cardJson(42, "Heat")}]") }
        show(MediaKind.Movie)

        compose.waitForText("Dune")
        compose.onNodeWithText("2021").assertExists()
        compose.onNodeWithText("Heat").assertExists()
        compose.onNodeWithText(text(R.string.tab_movies)).assertExists()

        compose.onNodeWithText("Heat").performClick()
        assertEquals(listOf(42), opened)
        assertEquals("/api/v1/titles?kind=Movie", test.routes.last("titles").path)
    }

    @Test
    fun NoShows_SaysSo() {
        test.routes.on("titles") { json("[]") }
        show(MediaKind.Show)

        compose.waitForText(text(R.string.library_no_shows))
        compose.onNodeWithText(text(R.string.library_retry)).assertDoesNotExist()
        assertEquals("/api/v1/titles?kind=Show", test.routes.last("titles").path)
    }

    @Test
    fun FailedRead_OffersRetry_WhichShowsTheCards() {
        test.routes.on("titles") { MockResponse().setResponseCode(SERVER_ERROR) }
            .on("titles") { json("[${cardJson(41, "Dune")}]") }
        show(MediaKind.Movie)

        compose.waitForText(text(R.string.library_load_failed))
        compose.onNodeWithText(text(R.string.library_retry)).performClick()

        compose.waitForText("Dune")
        compose.onNodeWithText(text(R.string.library_load_failed)).assertDoesNotExist()
    }

    private fun show(kind: MediaKind) {
        val grid = store.make { GridViewModel(test.library, listOf(kind)) }
        val (title, empty) = when (kind) {
            MediaKind.Movie -> R.string.tab_movies to R.string.library_no_movies
            MediaKind.Show -> R.string.tab_shows to R.string.library_no_shows
        }
        compose.setContent {
            val state by grid.state.collectAsStateWithLifecycle()
            ReelCabinTheme {
                GridScreen(
                    title = text(title),
                    empty = text(empty),
                    state = state,
                    images = previewImages(),
                    onOpen = { opened += it },
                    onSearch = {},
                    onRetry = grid::onRetry,
                )
            }
        }
    }

    private companion object {
        const val SERVER_ERROR = 500
    }
}
