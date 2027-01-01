package io.github.feluminais.reelcabin.ui

import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.hasScrollToKeyAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollToNode
import androidx.compose.ui.test.performTouchInput
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.BrowseState
import io.github.feluminais.reelcabin.library.BrowseTarget
import io.github.feluminais.reelcabin.library.BrowseTitle
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.net.CardState
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

/** A browse page, and the menu a long press on a card opens on it and on Home. */
@RunWith(RobolectricTestRunner::class)
class BrowseScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val opened = mutableListOf<Int>()
    private val reset = mutableListOf<String>()
    private val removed = mutableListOf<String>()
    private val removedFromContinue = mutableListOf<String>()
    private val watched = previewCard(1, "Heat", 1995).copy(
        state = CardState(canPlay = true, resumes = false, anyWatched = true, allWatched = true, onDisk = true, hiddenByEdit = false),
    )

    @Test
    fun ALibraryTitle_OpensItsPage_AndAnOnlineOneASheet() {
        compose.setContent {
            ReelCabinTheme {
                BrowseScreen(
                    BrowseTarget.Person(1, "Al Pacino"),
                    BrowseState(
                        listOf(BrowseTitle(watched, "Vincent Hanna")),
                        listOf(previewOnline),
                        previewPerson,
                        loading = false,
                        lookingOnline = false,
                    ),
                    previewImages(),
                    onOpen = { opened += it },
                    onRetry = {},
                    onFilter = {},
                    onBack = {},
                )
            }
        }

        compose.onNodeWithText("1995 · Vincent Hanna").assertExists()
        compose.onNodeWithText("Heat").performClick()
        assertEquals(listOf(1), opened)

        compose.onNode(hasScrollToKeyAction()).performScrollToNode(hasText(previewOnline.name))
        compose.onNodeWithText(previewOnline.name).performClick()
        compose.onNodeWithText(checkNotNull(previewOnline.overview)).assertExists()
        assertEquals(listOf(1), opened)
    }

    @Test
    fun ALongPress_OffersTheCardsActions() {
        home(connected = true)

        compose.onNodeWithText("Heat").performTouchInput { longClick() }
        compose.onNodeWithText(text(R.string.card_reset_progress)).assertIsEnabled().performClick()
        compose.onNodeWithText("Heat").performTouchInput { longClick() }
        compose.onNodeWithText(text(R.string.card_remove_recent)).performClick()

        assertEquals(listOf("Heat"), reset)
        assertEquals(listOf("Heat"), removed)
        assertEquals(emptyList(), opened)
    }

    @Test
    fun ALongPressOnContinueWatching_TakesTheTitleOffThatRow() {
        home(connected = true)

        compose.onNodeWithText("The Wire").performTouchInput { longClick() }
        compose.onNodeWithText(text(R.string.card_remove_recent)).assertDoesNotExist()
        compose.onNodeWithText(text(R.string.card_remove_continue)).performClick()

        assertEquals(listOf("The Wire"), removedFromContinue)
        assertEquals(emptyList(), removed)
    }

    @Test
    fun ATitleWithNoProgress_OffersNoReset() {
        home(connected = true)

        compose.onNodeWithText("Dune").performTouchInput { longClick() }

        compose.onNodeWithText(text(R.string.card_remove_recent)).assertExists()
        compose.onNodeWithText(text(R.string.card_reset_progress)).assertDoesNotExist()
    }

    @Test
    fun WithNoConnection_TheActionsAreOff_AndSayWhy() {
        home(connected = false)

        compose.onNodeWithText("Dune").performTouchInput { longClick() }

        compose.onNodeWithText(text(R.string.card_remove_recent)).assertIsNotEnabled()
        compose.onNodeWithText(text(R.string.card_not_connected), substring = true).assertExists()
    }

    private fun home(connected: Boolean) {
        compose.setContent {
            ReelCabinTheme {
                HomeScreen(
                    HomeState(
                        continueWatching = listOf(previewContinue(3, "The Wire", "S01E02", 600.0)),
                        recent = listOf(watched, previewCard(2, "Dune", 2021)),
                        loading = false,
                    ),
                    previewImages(),
                    onOpen = { opened += it },
                    onSearch = {},
                    onRetry = {},
                    menu = CardMenu(
                        connected,
                        onResetProgress = { reset += it.name },
                        onRemoveFromContinue = { removedFromContinue += it.name },
                        onRemoveFromRecent = { removed += it.name },
                    ),
                )
            }
        }
    }
}
