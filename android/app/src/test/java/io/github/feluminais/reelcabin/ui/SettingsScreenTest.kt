package io.github.feluminais.reelcabin.ui

import android.content.pm.PackageManager
import androidx.compose.material3.SnackbarHostState
import androidx.compose.runtime.getValue
import androidx.compose.runtime.remember
import androidx.compose.ui.test.assertIsDisplayed
import androidx.compose.ui.test.assertIsOff
import androidx.compose.ui.test.assertIsOn
import androidx.compose.ui.test.assertIsSelected
import androidx.compose.ui.test.hasAnyAncestor
import androidx.compose.ui.test.hasClickAction
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.isDialog
import androidx.compose.ui.test.junit4.v2.createComposeRule
import androidx.compose.ui.test.onNodeWithContentDescription
import androidx.compose.ui.test.onNodeWithText
import androidx.compose.ui.test.performClick
import androidx.compose.ui.test.performScrollTo
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.ConnectionStore
import io.github.feluminais.reelcabin.connect.Joined
import io.github.feluminais.reelcabin.connect.MemoryTokenStore
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.external.ExternalPlayer
import io.github.feluminais.reelcabin.library.AppTheme
import io.github.feluminais.reelcabin.library.PlaybackSettingsActions
import io.github.feluminais.reelcabin.library.PlayerChoice
import io.github.feluminais.reelcabin.library.Preferences
import io.github.feluminais.reelcabin.library.SettingsViewModel
import io.github.feluminais.reelcabin.library.SignOut
import io.github.feluminais.reelcabin.library.TestLibrary
import io.github.feluminais.reelcabin.net.ServerEndpoint
import io.github.feluminais.reelcabin.net.TestCertificate
import io.github.feluminais.reelcabin.player.QualitySettings
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.RuntimeEnvironment
import org.robolectric.Shadows.shadowOf
import kotlin.test.assertEquals
import kotlin.test.assertNull

// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class SettingsScreenTest {
    @get:Rule
    val compose = createComposeRule()

    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val scope = TestScope(main)
    private val test = TestLibrary(scope)
    private val store = ViewModelStore()
    private val tokens = MemoryTokenStore()
    private val connections by lazy { ConnectionStore(folder.root.resolve("connection.json")) }
    private val preferences by lazy { Preferences(folder.root.resolve("preferences.json"), main) }

    @After
    fun tearDown() {
        store.clear()
        test.close()
    }

    @Test
    fun Account_ShowsTheServerAndTheName() {
        show()

        compose.waitForText("Anna's PC")
        compose.onNodeWithText("192.168.1.20:47880").assertExists()
        compose.onNodeWithText("Anna").assertExists()
    }

    @Test
    fun PickingAPlayer_SelectsIt_AndKeepsIt() {
        show()
        compose.waitForText("Anna's PC")

        compose.onNodeWithText(text(R.string.settings_player_ask)).performScrollTo().performClick()

        compose.onNode(option(R.string.settings_player_ask)).assertIsSelected()
        assertEquals(Outcome.Ok(PlayerChoice.Ask), runBlocking { preferences.player() })
    }

    @Test
    fun AnotherPlayer_AsksWhichApp_AndNamesIt() {
        show()
        compose.waitForText("Anna's PC")

        compose.onNodeWithText(text(R.string.settings_player_another)).performScrollTo().performClick()
        compose.onNodeWithText(text(R.string.external_pick_title)).assertExists()
        compose.onNodeWithText(VLC.label).assertExists()
        compose.onNodeWithText(MPV.label).performClick()

        compose.onNodeWithText(text(R.string.external_pick_title)).assertDoesNotExist()
        compose.onNode(option(R.string.settings_player_another)).assertIsSelected()
        compose.onNodeWithText(MPV.label).assertExists()
    }

    @Test
    fun Theme_IsPickedFromItsDialog() {
        show()
        compose.waitForText("Anna's PC")

        compose.onNodeWithText(text(R.string.settings_theme)).performClick()
        compose.onNodeWithText(text(R.string.settings_theme_purple_haze)).performClick()

        compose.onNodeWithText(text(R.string.settings_theme_purple_haze)).assertExists()
        assertEquals(AppTheme.PurpleHaze, preferences.themeFlow.value)
    }

    @Test
    fun Gestures_ChangeOnTap() {
        show()
        compose.waitForText("Anna's PC")
        val swipes = compose.onNode(hasText(text(R.string.settings_swipes)) and hasClickAction())
        swipes.performScrollTo().assertIsOn()

        swipes.performClick()
        compose.onNodeWithText(text(R.string.settings_skip_seconds, SKIP)).performScrollTo().performClick()

        swipes.assertIsOff()
        compose.onNode(hasText(text(R.string.settings_skip_seconds, SKIP)) and hasClickAction()).assertIsSelected()
    }

    @Test
    fun Quality_OffersWhatFilmsStartAt_OnlyWhileItIsOn() {
        show()
        compose.waitForText("Anna's PC")
        val quality = compose.onNode(hasText(text(R.string.settings_quality)) and hasClickAction())
        quality.performScrollTo().assertIsOn()

        compose.onAllNodes(hasText("480p"))[1].performScrollTo().performClick()
        compose.onAllNodes(hasText("480p"))[1].assertIsSelected()
        assertEquals(Outcome.Ok(QualitySettings(away = "480p")), runBlocking { preferences.quality() })

        quality.performScrollTo().performClick()
        quality.assertIsOff()
        compose.onNodeWithText(text(R.string.settings_quality_at_home)).assertDoesNotExist()
        compose.onNodeWithText(text(R.string.settings_quality_away)).assertDoesNotExist()
    }

    @Test
    fun FloatOnHome_IsOffered_OnlyWhereThePhoneHasPictureInPicture() {
        val packages = shadowOf(RuntimeEnvironment.getApplication().packageManager)
        packages.setSystemFeature(PackageManager.FEATURE_PICTURE_IN_PICTURE, false)
        show()
        compose.waitForText("Anna's PC")
        compose.onNodeWithText(text(R.string.settings_float_on_home)).assertDoesNotExist()
    }

    @Test
    fun FloatOnHome_IsOn_AndTurnsOff() {
        val packages = shadowOf(RuntimeEnvironment.getApplication().packageManager)
        packages.setSystemFeature(PackageManager.FEATURE_PICTURE_IN_PICTURE, true)
        show()
        compose.waitForText("Anna's PC")
        val float = compose.onNode(hasText(text(R.string.settings_float_on_home)) and hasClickAction())
        float.performScrollTo().assertIsOn()

        float.performClick()

        float.assertIsOff()
    }

    @Test
    fun SignOut_AsksFirst_ThenSignsOut() {
        test.routes.on("sign-out") { MockResponse().setResponseCode(NO_CONTENT) }
        show()
        compose.waitForText("Anna's PC")

        compose.onNodeWithText(text(R.string.settings_sign_out)).performScrollTo().performClick()
        compose.onNodeWithText(text(R.string.settings_sign_out_question, "Anna's PC")).assertExists()
        compose.onNode(hasText(text(R.string.settings_sign_out)) and hasAnyAncestor(isDialog())).performClick()

        compose.waitFor { tokens.read() == null }
        assertNull(connections.read())
        assertEquals(1, test.routes.count("sign-out"))
    }

    @Test
    fun SignOut_Cancelled_KeepsTheAccount() {
        show()
        compose.waitForText("Anna's PC")

        compose.onNodeWithText(text(R.string.settings_sign_out)).performScrollTo().performClick()
        compose.onNodeWithText(text(R.string.settings_cancel)).performClick()

        compose.onNodeWithText(text(R.string.settings_sign_out_question, "Anna's PC")).assertDoesNotExist()
        assertEquals(TestLibrary.TOKEN, tokens.read())
    }

    private fun option(label: Int) = hasText(text(label)) and hasClickAction()

    @Test
    fun Credits_NameEverySourceOfTheTitles() {
        show()

        compose.onNodeWithContentDescription("TMDB").performScrollTo().assertIsDisplayed()
        for (credit in listOf(R.string.credits_tmdb, R.string.credits_imdb, R.string.credits_wikipedia)) {
            compose.onNodeWithText(text(credit)).performScrollTo().assertIsDisplayed()
        }
    }

    private fun show() {
        val endpoint = ServerEndpoint("Anna's PC", listOf("192.168.1.20:47880"), TestCertificate.fingerprint)
        // Saved on the test dispatcher, so the file is written before the page reads it.
        runBlocking { Account(connections, tokens, main).save(Joined(endpoint, TestLibrary.TOKEN, "Anna"), "Pixel 9") }
        val downloads = DownloadsRepository(
            FakeDownloadDb(),
            folder.root.resolve("downloads"),
            freeBytes = { 0 },
            start = {},
            scope = scope.backgroundScope,
        )
        val account = Account(connections, tokens, main)
        val signOut = SignOut(test.api, test.monitor, account, downloads, scope.backgroundScope)
        val settings = store.make {
            SettingsViewModel(account, preferences, signOut, downloads.all, players = { listOf(VLC, MPV) }, io = main)
        }
        compose.setContent {
            val state by settings.state.collectAsStateWithLifecycle()
            ReelCabinTheme {
                SettingsScreen(
                    state = state,
                    snackbars = remember { SnackbarHostState() },
                    onPlayerChange = settings::onPlayerChosen,
                    onAnotherPlayerPick = settings::onAnotherPlayerPicked,
                    onPickerDismiss = settings::onPickerDismissed,
                    onSignOut = settings::onSignOut,
                    onThemeChange = settings::onThemeChosen,
                    playback = PlaybackSettingsActions(
                        onSkipChange = settings::onSkipChosen,
                        onSwipesChange = settings::onSwipesChanged,
                        onFloatOnHomeChange = settings::onFloatOnHomeChanged,
                        onQualityShownChange = settings::onQualityShownChanged,
                        onQualityAtHomeChange = settings::onQualityAtHomeChosen,
                        onQualityAwayChange = settings::onQualityAwayChosen,
                    ),
                )
            }
        }
    }

    private companion object {
        const val SKIP = 30
        const val NO_CONTENT = 204
        val VLC = ExternalPlayer("org.videolan.vlc", "VLC")
        val MPV = ExternalPlayer("is.xyz.mpv", "mpv")
    }
}
