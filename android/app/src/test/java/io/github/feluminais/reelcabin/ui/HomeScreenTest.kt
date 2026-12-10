package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import coil3.ImageLoader
import io.github.feluminais.reelcabin.library.HomeViewModel
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.library.json
import io.github.feluminais.reelcabin.net.fixtureList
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

// UnconfinedTestDispatcher is still marked experimental, and so are the compose rule's waitUntil helpers.
@OptIn(ExperimentalCoroutinesApi::class, ExperimentalTestApi::class)
@RunWith(RobolectricTestRunner::class)
class HomeScreenTest {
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
    fun FailedRead_OffersRetry_WhichShowsTheRows() {
        test.routes.on("continue") { MockResponse().setResponseCode(SERVER_ERROR) }
            .on("continue") { json(fixtureList("ContinueItem")) }
            .on("recent") { MockResponse().setResponseCode(SERVER_ERROR) }
            .on("recent") { json(fixtureList("TitleCard")) }
        show(home())

        compose.waitUntilExactlyOneExists(hasText("Couldn't load this page"), TIMEOUT_MS)
        compose.onNodeWithText("Retry").performClick()

        compose.waitUntilExactlyOneExists(hasText("The Wire"), TIMEOUT_MS)
        compose.onNodeWithText("Heat").assertExists()
        compose.onNodeWithText("Couldn't load this page").assertDoesNotExist()
        compose.onNodeWithText("Heat").performClick()
        assertEquals(listOf(7), opened)
    }

    private fun home(): HomeViewModel =
        ViewModelProvider.create(store, viewModelFactory { initializer { HomeViewModel(test.library) } })[HomeViewModel::class]

    private fun show(home: HomeViewModel) {
        compose.setContent {
            val state by home.state.collectAsStateWithLifecycle()
            val context = LocalContext.current
            ReelCabinTheme {
                HomeScreen(
                    state,
                    remember { ImageLoader(context) },
                    onOpen = { opened += it },
                    onSearch = {},
                    onRetry = home::onRetry,
                )
            }
        }
    }

    private companion object {
        const val SERVER_ERROR = 500
        const val TIMEOUT_MS = 5_000L
    }
}
