package io.github.feluminais.reelcabin.ui

import androidx.compose.ui.test.hasSetTextAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.compose.ui.test.performTextInput
import androidx.lifecycle.ViewModelStore
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.ConnectViewModel
import io.github.feluminais.reelcabin.connect.ConnectionStore
import io.github.feluminais.reelcabin.connect.FakeJoiner
import io.github.feluminais.reelcabin.connect.FakeLocalNetwork
import io.github.feluminais.reelcabin.connect.FoundServer
import io.github.feluminais.reelcabin.connect.InvitePayload
import io.github.feluminais.reelcabin.connect.MemoryTokenStore
import io.github.feluminais.reelcabin.connect.NearbyFinder
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.TestCertificate
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import kotlin.test.assertEquals

// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class ConnectScreenTest {
    @get:Rule
    val compose = createComposeRule()

    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val scope = TestScope(main)
    private val store = ViewModelStore()
    private val tokens = MemoryTokenStore()

    @After
    fun tearDown() {
        store.clear()
    }

    @Test
    fun NothingNearby_SaysWhatToCheck() {
        show(FakeJoiner(), NearbyFinder())

        compose.waitForText(text(R.string.connect_nothing_found))
        compose.onNodeWithText(text(R.string.connect_search_again)).assertExists()
    }

    @Test
    fun SearchAgain_FindsTheServerOnceItIsOn() {
        val finder = NearbyFinder()
        show(FakeJoiner(), finder)
        compose.waitForText(text(R.string.connect_search_again))

        compose.onNodeWithText(text(R.string.connect_search_again)).performClick()

        assertEquals(2, finder.searches)
    }

    @Test
    fun PickingAServer_AsksForItsCode_ThenTheKnownPassword() {
        val paired = InvitePayload("Anna's PC", listOf(ADDRESS), TestCertificate.fingerprint, "invite-code")
        // The invite without a password is refused as for an account that has one, so the page asks for it.
        val joiner = FakeJoiner(
            paired = Outcome.Ok(paired),
            redeemed = Outcome.Err(AppError.Api(ApiErrorCode.WrongPassword)),
        )
        show(joiner, NearbyFinder(FoundServer(ADDRESS, TestCertificate.fingerprint, "Anna's PC", 1)))

        compose.waitForText("Anna's PC")
        compose.onNodeWithText("Anna's PC").performClick()
        compose.waitForText(text(R.string.connect_code_title))
        compose.onNodeWithText(text(R.string.connect_code_note, "Anna's PC")).assertExists()

        compose.onNode(hasSetTextAction()).performTextInput("481516")
        compose.onNodeWithText(text(R.string.connect_continue)).performScrollTo().performClick()

        compose.waitForText(text(R.string.connect_known_password_title))
        assertEquals(listOf(ADDRESS to "481516"), joiner.pairs)
        compose.onNodeWithText(text(R.string.connect_connect)).assertExists()
    }

    @Test
    fun WrongCode_SaysSo_AndStaysOnTheCode() {
        val joiner = FakeJoiner(paired = Outcome.Err(AppError.Api(ApiErrorCode.WrongCode)))
        show(joiner, NearbyFinder(FoundServer(ADDRESS, TestCertificate.fingerprint, "Anna's PC", 1)))
        compose.waitForText("Anna's PC")
        compose.onNodeWithText("Anna's PC").performClick()
        compose.waitForText(text(R.string.connect_code_title))

        compose.onNode(hasSetTextAction()).performTextInput("481516")
        compose.onNodeWithText(text(R.string.connect_continue)).performScrollTo().performClick()

        compose.waitForText(text(R.string.connect_wrong_code))
        compose.onNodeWithText(text(R.string.connect_code_title)).assertExists()
    }

    @Test
    fun Back_FromTheCode_ReturnsToTheStart() {
        show(FakeJoiner(), NearbyFinder(FoundServer(ADDRESS, TestCertificate.fingerprint, "Anna's PC", 1)))
        compose.waitForText("Anna's PC")
        compose.onNodeWithText("Anna's PC").performClick()
        compose.waitForText(text(R.string.connect_code_title))

        compose.onNodeWithText(text(R.string.connect_back)).performScrollTo().performClick()

        compose.waitFor(hasText(text(R.string.connect_invite)))
        compose.onNodeWithText(text(R.string.connect_code_title)).assertDoesNotExist()
    }

    private fun show(joiner: FakeJoiner, finder: NearbyFinder) {
        val account = Account(ConnectionStore(folder.root.resolve("connection.json")), tokens, main)
        val downloads = DownloadsRepository(
            FakeDownloadDb(),
            folder.root.resolve("downloads"),
            freeBytes = { 0 },
            start = {},
            scope = scope.backgroundScope,
        )
        val connect = store.make {
            ConnectViewModel(account, joiner, finder, FakeLocalNetwork(needsAsking = false), downloads, "Pixel 9")
        }
        compose.setContent { ReelCabinTheme { ConnectScreen(connect) } }
    }

    private companion object {
        const val ADDRESS = "192.168.1.20:47880"
    }
}
