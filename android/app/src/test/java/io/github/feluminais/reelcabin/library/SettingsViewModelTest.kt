package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.ConnectionStore
import io.github.feluminais.reelcabin.connect.Joined
import io.github.feluminais.reelcabin.connect.MemoryTokenStore
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.bytes
import io.github.feluminais.reelcabin.downloads.download
import io.github.feluminais.reelcabin.external.ExternalPlayer
import io.github.feluminais.reelcabin.net.ApiErrorBody
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.MeReply
import io.github.feluminais.reelcabin.net.ServerEndpoint
import io.github.feluminais.reelcabin.net.TestCertificate
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.player.QualityPick
import io.github.feluminais.reelcabin.player.QualitySettings
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class SettingsViewModelTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val tokens = MemoryTokenStore()
    private val connections by lazy { ConnectionStore(folder.root.resolve("connection.json")) }
    private val preferences by lazy { Preferences(folder.root.resolve("preferences.json"), main) }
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
    fun Settings_ShowsTheServerAndAccount_AndKeepsThePlayer() = runTest(main) {
        val test = joined()
        val vm = settings(test)

        val state = vm.state.first { it.accountName.isNotEmpty() }
        assertEquals("Anna's PC", state.serverName)
        assertEquals("192.168.1.20:47880", state.address)
        assertEquals("Anna", state.accountName)
        assertEquals(PlayerChoice.BuiltIn, state.player)

        vm.onPlayerChosen(PlayerChoice.Ask)

        assertEquals(PlayerChoice.Ask, vm.state.value.player)
        assertEquals(PlayerChoice.Ask, settings(test).state.first { it.accountName.isNotEmpty() }.player)
    }

    @Test
    fun Theme_StartsAtDefault_AndIsKeptAndPublished() = runTest(main) {
        val test = joined()
        val vm = settings(test)
        assertEquals(AppTheme.Default, vm.state.first { it.accountName.isNotEmpty() }.theme)

        vm.onThemeChosen(AppTheme.PurpleHaze)

        assertEquals(AppTheme.PurpleHaze, vm.state.value.theme)
        assertEquals(AppTheme.PurpleHaze, preferences.themeFlow.value)
        assertEquals(AppTheme.PurpleHaze, settings(test).state.first { it.accountName.isNotEmpty() }.theme)
    }

    @Test
    fun Gestures_StartAt10sWithSwipes_AndAreKept() = runTest(main) {
        val test = joined()
        val vm = settings(test)
        assertEquals(Gestures(), vm.state.first { it.accountName.isNotEmpty() }.gestures)

        vm.onSkipChosen(30)
        vm.onSwipesChanged(false)
        vm.onFloatOnHomeChanged(false)
        vm.onChatBubblesChanged(false)
        vm.onEndSkipsCreditsChanged(false)

        val kept = Gestures(skipSeconds = 30, swipes = false, floatOnHome = false, chatBubbles = false, endSkipsCredits = false)
        assertEquals(kept, vm.state.value.gestures)
        assertEquals(kept, settings(test).state.first { it.accountName.isNotEmpty() }.gestures)
    }

    @Test
    fun Quality_StartsAsTheFileAtHomeAndAutoAway_AndIsKept() = runTest(main) {
        val test = joined()
        val vm = settings(test)
        assertEquals(
            QualitySettings(shown = true, atHome = QualityPick.ORIGINAL, away = QualityPick.AUTO),
            vm.state.first { it.accountName.isNotEmpty() }.quality,
        )

        vm.onQualityAtHomeChosen("1080p")
        vm.onQualityAwayChosen("480p")
        vm.onQualityShownChanged(false)

        val kept = QualitySettings(shown = false, atHome = "1080p", away = "480p")
        assertEquals(kept, vm.state.value.quality)
        assertEquals(kept, settings(test).state.first { it.accountName.isNotEmpty() }.quality)
        assertEquals(Outcome.Ok(kept), preferences.quality())
    }

    // Saved by a version that offers it, and shown here as no choice at all otherwise.
    @Test
    fun AQualityThisVersionDoesNotOffer_IsTheStandardOne() = runTest(main) {
        folder.root.resolve("preferences.json").writeText("""{"quality":{"atHome":"8k","away":"240p"}}""")

        assertEquals(Outcome.Ok(QualitySettings()), preferences.quality())
    }

    @Test
    fun TrackDefaults_AreKeptWhenSettingsReopens() = runTest(main) {
        val test = joined()
        val vm = settings(test)
        assertEquals(PlaybackTracks(), vm.state.first { it.accountName.isNotEmpty() }.tracks)

        vm.onAudioLanguageChosen("ja")
        vm.onSubtitlesChosen(PlaybackTracks.OFF)

        val expected = PlaybackTracks("ja", PlaybackTracks.OFF)
        assertEquals(expected, vm.state.value.tracks)
        assertEquals(expected, settings(test).state.first { it.accountName.isNotEmpty() }.tracks)
    }

    @Test
    fun AnotherPlayer_AsksWhichOne_AndKeepsIt() = runTest(main) {
        val test = joined()
        val vm = settings(test)
        vm.state.first { it.accountName.isNotEmpty() }

        vm.onPlayerChosen(PlayerChoice.AnotherPlayer)

        assertEquals(listOf(VLC, MPV), vm.state.value.picking)
        assertEquals(PlayerChoice.BuiltIn, vm.state.value.player)

        vm.onAnotherPlayerPicked(MPV)

        assertNull(vm.state.value.picking)
        assertEquals(PlayerChoice.AnotherPlayer, vm.state.value.player)
        assertEquals(MPV.label, vm.state.value.anotherPlayer)
        val reopened = settings(test).state.first { it.accountName.isNotEmpty() }
        assertEquals(PlayerChoice.AnotherPlayer, reopened.player)
        assertEquals(MPV.label, reopened.anotherPlayer)
    }

    @Test
    fun AnotherPlayer_Dismissed_KeepsTheChoice() = runTest(main) {
        val test = joined()
        val vm = settings(test)
        vm.state.first { it.accountName.isNotEmpty() }

        vm.onPlayerChosen(PlayerChoice.AnotherPlayer)
        vm.onPickerDismissed()

        assertNull(vm.state.value.picking)
        assertEquals(PlayerChoice.BuiltIn, vm.state.value.player)
        assertEquals(PlayerChoice.BuiltIn, settings(test).state.first { it.accountName.isNotEmpty() }.player)
    }

    @Test
    fun SignOut_ClearsTokenAndConnection() = runTest(main) {
        val test = joined()
        test.routes.on("sign-out") { MockResponse().setResponseCode(204) }
        val signOut = signOut(test)
        val vm = settings(test, signOut)
        val events = mutableListOf<SettingsEvent>()
        backgroundScope.launch { vm.events.collect { events += it } }

        vm.onSignOut()
        signOut.progress.first { it == SignOutProgress.SignedOut }

        assertEquals(emptyList(), events)
        assertNull(tokens.read())
        assertNull(connections.read())
        val told = test.routes.last("sign-out")
        assertEquals("POST", told.method)
        assertEquals("Bearer ${TestLibrary.TOKEN}", told.getHeader("Authorization"))
    }

    // The screen asks "Delete downloads and sign out?" first. The answer Yes is onSignOut.
    @Test
    fun SignOutHere_DeletesAfterConfirming() = runTest(main) {
        val test = joined()
        test.routes.on("sign-out") { MockResponse().setResponseCode(204) }
        val kept = folder.newFolder("downloads").resolve("7.mkv").apply { writeBytes(bytes(1000)) }
        val db = FakeDownloadDb(download(state = DownloadState.Done, doneBytes = 1000, localName = kept.name))
        val downloads = DownloadsRepository(db, kept.parentFile!!, freeBytes = { 0 }, start = {}, scope = backgroundScope)
        val signOut = signOut(test, downloads)
        val vm = settings(test, signOut, downloads)

        assertTrue(vm.state.first { it.accountName.isNotEmpty() && it.hasDownloads }.hasDownloads)
        assertTrue(kept.exists())

        vm.onSignOut()
        signOut.progress.first { it == SignOutProgress.SignedOut }

        assertEquals(emptyList(), db.now)
        assertFalse(kept.exists())
        assertNull(tokens.read())
        assertNull(connections.read())
    }

    // A server that signed this phone out, or shows another certificate, isn't told anything.
    @Test
    fun SignOut_AfterTheServerSignedUsOut_TellsItNothing() = runTest(main) {
        val test = joined()
        test.monitor.report(AppError.SignedOut)
        val vm = settings(test)

        vm.onSignOut()
        eventually { tokens.read() == null }

        assertEquals(0, test.routes.count("sign-out"))
        assertNull(connections.read())
    }

    @Test
    fun AccountName_UpdatesLiveFromSync_AndCanRenameFromSettings() = runTest(main) {
        val test = joined()
        val account = Account(connections, tokens, main)
        val profile = AccountProfile(connections.read()!!, test.api, test.monitor, account)
        val vm = settings(test, accountProfile = profile)
        val events = mutableListOf<SettingsEvent>()
        backgroundScope.launch { vm.events.collect { events += it } }

        // Server-side rename reaches Settings live through sync.
        test.routes.on("me") { json(MeReply("OwnerRenamed", "OwnerRenamed")) }
        profile.sync()
        eventually { vm.state.value.accountName == "OwnerRenamed" }
        assertEquals("OwnerRenamed", vm.state.value.accountName)

        // Rename refused when taken keeps the dialog open with an error, then accepted updates the name.
        var taken = true
        test.routes.on("me/name") {
            if (taken) {
                MockResponse().setResponseCode(409).setBody(ApiJson.encodeToString(ApiErrorBody(ApiErrorCode.NameTaken)))
            } else {
                json(MeReply("Andriko", "Andriko"))
            }
        }
        vm.onRenameStart()
        assertTrue(vm.state.value.renaming)
        assertEquals("OwnerRenamed", vm.renameInput)
        vm.onRenameChange("TakenName")
        vm.onRenameSave()
        eventually { !vm.state.value.savingName }
        assertTrue(vm.state.value.renaming)
        assertEquals(RenameError.Taken, vm.state.value.renameError)

        taken = false
        vm.onRenameChange("Andriko")
        vm.onRenameSave()
        eventually { !vm.state.value.savingName }
        assertFalse(vm.state.value.renaming)
        eventually { vm.state.value.accountName == "Andriko" }
        assertEquals("Andriko", vm.state.value.accountName)
        assertEquals(listOf<SettingsEvent>(SettingsEvent.NameUpdated), events)
    }

    private suspend fun TestScope.joined(): TestLibrary {
        val endpoint = ServerEndpoint("Anna's PC", listOf("192.168.1.20:47880"), TestCertificate.fingerprint)
        Account(connections, tokens, main).save(Joined(endpoint, TestLibrary.TOKEN, "Anna"), "Pixel 9")
        return TestLibrary(this).also(libraries::add)
    }

    private fun TestScope.settings(
        test: TestLibrary,
        signOut: SignOut = signOut(test),
        downloads: DownloadsRepository = noDownloads(),
        accountProfile: AccountProfile? = null,
    ): SettingsViewModel = SettingsViewModel(
        account = Account(connections, tokens, main),
        preferences = preferences,
        signOut = signOut,
        downloads = downloads.all,
        players = { listOf(VLC, MPV) },
        accountProfile = accountProfile,
        io = main,
    ).also { viewModels.add(it) }

    private fun TestScope.signOut(test: TestLibrary, downloads: DownloadsRepository = noDownloads()): SignOut =
        SignOut(test.api, test.monitor, Account(connections, tokens, main), downloads, backgroundScope)

    private fun TestScope.noDownloads() =
        DownloadsRepository(FakeDownloadDb(), folder.root.resolve("none"), freeBytes = { 0 }, start = {}, scope = backgroundScope)

    private companion object {
        val VLC = ExternalPlayer("org.videolan.vlc", "VLC")
        val MPV = ExternalPlayer("is.xyz.mpv", "mpv")
    }
}
