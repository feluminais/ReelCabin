package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.assertIsEnabled
import androidx.compose.ui.test.assertIsNotEnabled
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.longClick
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performTouchInput
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.library.HomeState
import io.github.feluminais.reelcabin.library.SavedState
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.library.TitleKey
import io.github.feluminais.reelcabin.library.key
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.ui.library.OnlineTitleDetails
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

/** The Saved page, its row on Home, and the button in the sheet of a title the library doesn't have. */
@RunWith(RobolectricTestRunner::class)
class SavedScreenTest {
    @get:Rule
    val compose = createComposeRule()

    private val opened = mutableListOf<Int>()
    private val toggled = mutableListOf<TitleKey>()
    private val removed = mutableListOf<TitleKey>()
    private val sicario = previewSaved.first()
    private val heat = previewSaved[1]
    private val all = SavedState(previewSaved, previewSaved, loading = false)

    @Test
    fun ALibraryTitle_OpensItsPage_AndAnotherASheet_WhereItCanBeTakenOff() {
        page(all)

        compose.onNodeWithText("1995 · " + text(R.string.browse_library)).assertExists()
        compose.onNodeWithText("Heat").performClick()
        assertEquals(listOf(1), opened)

        compose.onNodeWithText("Sicario").performClick()
        compose.onNodeWithText(checkNotNull(sicario.overview)).assertExists()
        compose.onNodeWithText(text(R.string.saved_remove)).performClick()
        assertEquals(listOf(sicario.key), toggled)
        assertEquals(listOf(1), opened)
    }

    @Test
    fun ALongPress_TakesATitleOff() {
        page(all)

        compose.onNodeWithText("Heat").performTouchInput { longClick() }
        compose.onNodeWithText(text(R.string.saved_remove)).performClick()

        assertEquals(listOf(heat.key), removed)
    }

    @Test
    fun WithNoConnection_ChangesAreOff_AndSayWhy() {
        page(all, connected = false)

        compose.onNodeWithText("Sicario").performClick()

        compose.onNodeWithText(text(R.string.saved_remove)).assertIsNotEnabled()
        compose.onNodeWithText(text(R.string.card_not_connected)).assertExists()
    }

    @Test
    fun AnEmptyList_SaysHowToFillIt_AndFiltersThatHideAllSayNoMatches() {
        var state by mutableStateOf(SavedState(emptyList(), loading = false))
        compose.setContent { ReelCabinTheme { Page(state, connected = true) } }
        compose.onNodeWithText(text(R.string.saved_none)).assertExists()
        compose.onNodeWithContentDescription(text(R.string.filters)).assertDoesNotExist()

        state = all.copy(shown = emptyList(), filter = TitleFilter(kind = TitleKind.Show))
        compose.onNodeWithText(text(R.string.library_no_matches)).assertExists()
        compose.onNodeWithContentDescription(text(R.string.filters_on, 1)).assertExists()
    }

    @Test
    fun TheSheet_SaysWhatHappensToTheTitle() {
        var state by mutableStateOf(all)
        val key = previewOnline.key
        compose.setContent {
            ReelCabinTheme { OnlineTitleDetails(previewOnline, previewImages(), saved = titles(state, connected = true)) }
        }

        compose.onNodeWithText(text(R.string.saved_save)).performClick()
        assertEquals(listOf(key), toggled)
        state = all.copy(busy = setOf(key))
        compose.onNodeWithText(text(R.string.saved_saving)).assertIsNotEnabled()
        state = all.copy(notSaved = key)
        compose.onNodeWithText(text(R.string.saved_save)).assertIsEnabled()
        compose.onNodeWithText(text(R.string.title_mark_not_saved)).assertExists()
    }

    @Test
    fun HomesRow_LeadsToThePage() {
        var pages = 0
        compose.setContent {
            ReelCabinTheme {
                HomeScreen(
                    HomeState(recent = listOf(previewCard(2, "Dune", 2021)), loading = false),
                    previewImages(),
                    onOpen = { opened += it },
                    onSearch = {},
                    onRetry = {},
                    saved = HomeSaved(titles(all, connected = true), onOpenAll = { pages++ }),
                )
            }
        }

        compose.onNodeWithText("Heat").performClick()
        compose.onNodeWithText(text(R.string.saved)).performClick()

        assertEquals(listOf(1), opened)
        assertEquals(1, pages)
    }

    private fun titles(state: SavedState, connected: Boolean) =
        SavedTitles(state, connected, onToggle = { toggled += it }, onRemove = { removed += it })

    private fun page(state: SavedState, connected: Boolean = true) {
        compose.setContent { ReelCabinTheme { Page(state, connected) } }
    }

    @Composable
    private fun Page(state: SavedState, connected: Boolean) {
        SavedScreen(
            titles(state, connected),
            previewImages(),
            onOpen = { opened += it },
            onSort = {},
            onFilter = {},
            onRetry = {},
            onBack = {},
        )
    }
}
