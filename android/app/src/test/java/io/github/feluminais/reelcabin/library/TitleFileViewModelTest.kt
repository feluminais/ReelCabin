package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.notFound
import io.github.feluminais.reelcabin.player.PlaybackTracks
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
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
import java.io.File
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertIs
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class TitleFileViewModelTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()
    private val viewModels = TestViewModels()
    private val preferences by lazy { Preferences(File(folder.root, "settings.json")) }
    private val tracks by lazy { TitleTracks(File(folder.root, "title-tracks.json")) }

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
    fun MediaInfo_IsRead_AndTriedAgain() = runTest(main) {
        val vm = viewModel({ MockResponse().setResponseCode(503).setBody("""{"code":"Busy"}""") }, { json(fixture("MediaInfoReply")) })
        assertNull(vm.info.value)

        vm.onInfoOpened(12)
        assertEquals(MediaInfoState.Loading, vm.info.value)
        assertEquals(MediaInfoState.Failed, vm.info.first { it != MediaInfoState.Loading })

        vm.onInfoRetry()
        assertIs<MediaInfoState.Ready>(vm.info.first { it != MediaInfoState.Loading })

        vm.onInfoClosed()
        assertNull(vm.info.value)
    }

    @Test
    fun AnOlderServer_IsSaidToNeedAnUpdate() = runTest(main) {
        val vm = viewModel({ notFound() })

        vm.onInfoOpened(12)

        assertEquals(MediaInfoState.ServerBehind, vm.info.first { it != MediaInfoState.Loading })
    }

    @Test
    fun APick_IsKeptForTheTitle_AndResetTakesItAway() = runTest(main) {
        preferences.setAudioLanguage("en")
        val vm = viewModel({ json(fixture("MediaInfoReply")) })
        vm.onTracksOpened(12)
        val opened = checkNotNull(vm.picking.first { it?.choices != null })
        assertEquals(PlaybackTracks("en"), opened.defaults)
        assertEquals(listOf("en"), opened.choices?.audio?.map { it.code })
        assertFalse(vm.edited.value)

        vm.onSubtitlesPicked("uk")
        vm.edited.first { it }
        assertEquals(PlaybackTracks("en", "uk"), tracks.over(TITLE, opened.defaults))

        vm.onTracksReset()
        vm.edited.first { !it }
        assertEquals(PlaybackTracks("en"), tracks.over(TITLE, opened.defaults))
    }

    @Test
    fun TracksThatCannotBeRead_AreStillThereToPick() = runTest(main) {
        val vm = viewModel({ notFound() })

        vm.onTracksOpened(12)

        val state = checkNotNull(vm.picking.first { it?.choices != null })
        assertNull(state.choices?.audio)
        assertNull(state.choices?.subtitles)
    }

    @Test
    fun APickThatCannotBeKept_SaysSo_AndGoesBack() = runTest(main) {
        val vm = viewModel({ notFound() })
        vm.onTracksOpened(12)
        vm.picking.first { it?.choices != null }
        assertTrue(File(folder.root, "title-tracks.json").mkdir())

        vm.onAudioPicked("ja")

        val state = checkNotNull(vm.picking.first { it?.notSaved == true })
        assertEquals(PlaybackTracks(), state.picked)
        assertFalse(vm.edited.value)
    }

    private fun TestScope.viewModel(vararg info: () -> MockResponse): TitleFileViewModel {
        val test = TestLibrary(this).also(libraries::add)
        info.forEach { test.routes.on("files/12/media-info", it) }
        return viewModels.add(TitleFileViewModel(test.library, tracks, preferences, TITLE))
    }

    private companion object {
        const val TITLE = 7
    }
}
