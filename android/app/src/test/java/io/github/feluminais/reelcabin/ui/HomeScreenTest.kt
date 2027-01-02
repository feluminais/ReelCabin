package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.HomeViewModel
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.fixtureList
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
import java.time.LocalDate
import kotlin.test.assertEquals

// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class HomeScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val test = TestLibrary(TestScope(UnconfinedTestDispatcher()))
    private val store = ViewModelStore()
    private val opened = mutableListOf<Int>()
    private var searches = 0

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun BeforeTheServerAnswers_ShowsTheSpinner() {
        test.routes.on("continue") { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }
            .on("recent") { MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE) }
        show()

        compose.onNode(spinner).assertExists()
        compose.onNodeWithText(text(R.string.library_load_failed)).assertDoesNotExist()
    }

    @Test
    fun Rows_ShowContinueAndRecent_AndOpenTheirTitle() {
        test.routes.on("continue") { json(fixtureList("ContinueItem")) }
            .on("recent") { json("[${cardJson(41, "Dune")}]") }
        show()

        compose.waitForText("Dune")
        compose.onNodeWithText(text(R.string.library_continue)).assertExists()
        compose.onNodeWithText(text(R.string.library_recent)).assertExists()
        compose.onNodeWithText("S01E02").assertExists()
        compose.onNode(spinner).assertDoesNotExist()

        compose.onNodeWithText("The Wire").performClick()
        compose.onNodeWithText("Dune").performClick()
        assertEquals(listOf(7, 41), opened)
    }

    @Test
    fun Upcoming_SaysTheDayAndTheEpisode_AndOpensTheShow() {
        test.routes.on("continue") { json("[]") }.on("recent") { json("[]") }.on("upcoming") { json(fixtureList("UpcomingEpisode")) }
        show(today = LocalDate.of(2026, 12, 8))

        compose.waitForText(text(R.string.library_upcoming))
        compose.onNodeWithText("${text(R.string.library_tomorrow)}\nS02E01-E03").assertExists()
        compose.onNodeWithText("Heat").performClick()
        assertEquals(listOf(7), opened)
    }

    @Test
    fun NothingShared_SaysSo_WithoutRetry() {
        test.routes.on("continue") { json("[]") }.on("recent") { json("[]") }
        show()

        compose.waitForText(text(R.string.library_nothing_shared))
        compose.onNodeWithText(text(R.string.library_retry)).assertDoesNotExist()
        compose.onNodeWithText(text(R.string.library_continue)).assertDoesNotExist()
    }

    @Test
    fun FailedRead_OffersRetry_WhichShowsTheRows() {
        test.routes.on("continue") { MockResponse().setResponseCode(SERVER_ERROR) }
            .on("continue") { json(fixtureList("ContinueItem")) }
            .on("recent") { MockResponse().setResponseCode(SERVER_ERROR) }
            .on("recent") { json(fixtureList("TitleCard")) }
        show()

        compose.waitForText(text(R.string.library_load_failed))
        compose.onNodeWithText(text(R.string.library_retry)).performClick()

        compose.waitForText("The Wire")
        compose.onNodeWithText("Heat").assertExists()
        compose.onNodeWithText(text(R.string.library_load_failed)).assertDoesNotExist()
    }

    @Test
    fun Search_IsOneTapAway() {
        test.routes.on("continue") { json("[]") }.on("recent") { json(fixtureList("TitleCard")) }
        show()
        compose.waitFor(hasText("Heat"))

        compose.onNodeWithContentDescription(text(R.string.library_search)).performClick()

        assertEquals(1, searches)
    }

    private fun show(today: LocalDate = LocalDate.of(2026, 12, 2)) {
        val home = store.make { HomeViewModel(test.library, today = { today }) }
        compose.setContent {
            val state by home.state.collectAsStateWithLifecycle()
            ReelCabinTheme {
                HomeScreen(
                    state,
                    previewImages(),
                    onOpen = { opened += it },
                    onSearch = { searches++ },
                    onRetry = home::onRetry,
                )
            }
        }
    }

    private companion object {
        const val SERVER_ERROR = 500
    }
}
