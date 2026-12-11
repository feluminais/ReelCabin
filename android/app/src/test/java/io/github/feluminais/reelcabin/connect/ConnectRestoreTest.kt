package io.github.feluminais.reelcabin.connect

import android.os.Bundle
import android.os.Parcel
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.LifecycleRegistry
import androidx.lifecycle.SAVED_STATE_REGISTRY_OWNER_KEY
import androidx.lifecycle.VIEW_MODEL_STORE_OWNER_KEY
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.ViewModelStoreOwner
import androidx.lifecycle.enableSavedStateHandles
import androidx.lifecycle.viewmodel.MutableCreationExtras
import androidx.savedstate.SavedStateRegistry
import androidx.savedstate.SavedStateRegistryController
import androidx.savedstate.SavedStateRegistryOwner
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.Owner
import io.github.feluminais.reelcabin.downloads.download
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ServerEndpoint
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import java.util.Base64
import kotlin.test.assertEquals
import kotlin.test.assertTrue

/**
 * Android ending the process while the viewer is in another app: each test saves the state as an activity does, passes
 * it through a parcel as the system does, and makes the view model again from it through the app's factory.
 */
// UnconfinedTestDispatcher is still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
@RunWith(RobolectricTestRunner::class)
class ConnectRestoreTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val tokens = MemoryTokenStore()
    private val connections by lazy { ConnectionStore(folder.root.resolve("connection.json")) }
    private val screens = mutableListOf<Screen>()
    private val scope = TestScope(main)

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        screens.forEach { it.viewModelStore.clear() }
        Dispatchers.resetMain()
    }

    @Test
    fun Start_KeepsTheTypedInvite() = runTest(main) {
        val before = screen()
        val vm = before.connect()
        vm.onOpened()
        vm.onInviteChanged("mb1-half a paste")

        val after = screen(before.save()).connect()

        assertEquals(ConnectStep.Start, after.step.value)
        assertEquals("mb1-half a paste", after.form.invite)
        assertEquals("", after.form.code)
    }

    @Test
    fun Code_KeepsTheServerAndTheTypedCode() = runTest(main) {
        val before = screen()
        val vm = before.connect(finder = NearbyFinder(ANNAS_PC))
        vm.onOpened()
        vm.onPick((vm.nearby.value as Nearby.Found).servers.single())
        vm.onCodeChanged("481 5")

        val joiner = FakeJoiner(Outcome.Ok(Invite.decode(invite())!!), refused(ApiErrorCode.WrongPassword))
        val after = screen(before.save()).connect(joiner)

        assertEquals(ConnectStep.Code, after.step.value)
        assertEquals("Anna's PC", after.serverName.value)
        assertEquals("481 5", after.form.code)

        after.onCodeChanged("481 516")
        after.onContinue()
        assertEquals(listOf(ANNAS_PC.address to "481516"), joiner.pairs)
        assertEquals(ConnectStep.KnownPassword, after.step.value)
    }

    // Restored into a later step, the nearby list is searched on the way back to the first.
    @Test
    fun RestoredCode_SearchesWhenBack() = runTest(main) {
        val before = screen()
        val vm = before.connect(finder = NearbyFinder(ANNAS_PC))
        vm.onOpened()
        vm.onPick((vm.nearby.value as Nearby.Found).servers.single())

        val finder = NearbyFinder(ANNAS_PC)
        val after = screen(before.save()).connect(finder = finder)
        after.onOpened()
        assertEquals(0, finder.searches)

        after.onBack()

        assertEquals(ConnectStep.Start, after.step.value)
        assertEquals(1, finder.searches)
        assertEquals(listOf("Anna's PC"), (after.nearby.value as Nearby.Found).servers.map { it.name })
    }

    @Test
    fun NewPassword_FromAnInvite_ComesBackWithEmptyPasswords() = runTest(main) {
        val before = screen()
        val vm = before.connect(FakeJoiner(redeemed = refused(ApiErrorCode.PasswordTooShort)))
        vm.onOpened()
        vm.onInviteChanged(invite())
        vm.onContinue()
        vm.onPasswordChanged(PASSWORD)
        vm.onRepeatChanged(PASSWORD)
        assertEquals(ConnectStep.NewPassword, vm.step.value)

        val saved = before.save()
        assertNoneOf(saved, PASSWORD)

        val joiner = FakeJoiner(redeemed = refused(ApiErrorCode.Locked))
        val after = screen(saved).connect(joiner)
        assertEquals(ConnectStep.NewPassword, after.step.value)
        assertEquals("Library", after.serverName.value)
        assertEquals(invite(), after.form.invite)
        assertEquals("", after.form.password)
        assertEquals("", after.form.repeat)

        // The invite is back too: one Continue sends the password with it.
        after.onPasswordChanged(PASSWORD)
        after.onRepeatChanged(PASSWORD)
        after.onContinue()
        assertEquals(listOf<String?>(PASSWORD), joiner.passwords)
    }

    @Test
    fun KnownPassword_FromAnInvite_ComesBackWithAnEmptyPassword() = runTest(main) {
        val before = screen()
        val vm = before.connect(FakeJoiner(redeemed = refused(ApiErrorCode.WrongPassword)))
        vm.onOpened()
        vm.onInviteChanged(invite())
        vm.onContinue()
        vm.onPasswordChanged(PASSWORD)

        val saved = before.save()
        assertNoneOf(saved, PASSWORD)

        val after = screen(saved).connect()
        assertEquals(ConnectStep.KnownPassword, after.step.value)
        assertEquals("Library", after.serverName.value)
        assertEquals("", after.form.password)
    }

    // The invite a code got holds a one-time secret and the code is spent, so the code step comes back empty.
    @Test
    fun Password_AfterACode_GoesBackToTheCode() = runTest(main) {
        val before = screen()
        val joiner = FakeJoiner(Outcome.Ok(Invite.decode(invite())!!), refused(ApiErrorCode.WrongPassword))
        val vm = before.connect(joiner, NearbyFinder(ANNAS_PC))
        vm.onOpened()
        vm.onPick((vm.nearby.value as Nearby.Found).servers.single())
        vm.onCodeChanged("481516")
        vm.onContinue()
        vm.onPasswordChanged(PASSWORD)
        assertEquals(ConnectStep.KnownPassword, vm.step.value)

        val saved = before.save()
        assertNoneOf(saved, PASSWORD, INVITE_CODE, "481516")

        val after = screen(saved).connect()
        assertEquals(ConnectStep.Code, after.step.value)
        assertEquals("Anna's PC", after.serverName.value)
        assertEquals("", after.form.code)
        assertEquals("", after.form.password)
    }

    // Redeemed but not saved: the token lives only in memory and the invite is spent.
    @Test
    fun Redeemed_ButNotSaved_GoesBackToTheStart() = runTest(main) {
        val before = screen()
        val db = FakeDownloadDb(download(fileId = 7, state = DownloadState.Locked, owner = Owner("Anna", PRINT)))
        val redeemed = Joined(ServerEndpoint("Library", listOf("media.example.net:47880"), PRINT), TOKEN, "Bob")
        val vm = before.connect(FakeJoiner(redeemed = Outcome.Ok(redeemed)), downloads = repository(db))
        vm.onOpened()
        vm.onInviteChanged(invite())
        vm.onContinue()
        assertEquals(ConnectMessage.OtherDownloads, vm.notice.value?.message)

        val saved = before.save()
        assertNoneOf(saved, TOKEN)

        val after = screen(saved).connect()
        assertEquals(ConnectStep.Start, after.step.value)
        assertEquals(invite(), after.form.invite)
    }

    @Test
    fun SavedConnection_StillOpensConnected() = runTest(main) {
        val before = screen()
        before.connect().onInviteChanged("mb1-half a paste")
        val saved = before.save()
        val joined = Joined(ServerEndpoint("Library", listOf("a:1"), PRINT), TOKEN, "Anna")
        Account(connections, tokens, main).save(joined, "Pixel 9")

        val after = screen(saved).connect()

        assertEquals(ConnectStep.Connected, after.step.value)
    }

    // The field takes any paste: one too large to keep is left out rather than failing the save.
    @Test
    fun HugePaste_IsNotKept() = runTest(main) {
        val before = screen()
        val vm = before.connect()
        vm.onInviteChanged("x".repeat(1_000_000))

        val after = screen(before.save()).connect()

        assertEquals(ConnectStep.Start, after.step.value)
        assertEquals("", after.form.invite)
    }

    // Saving happens only when Android asks: each key still reaches the field at once.
    @Test
    fun Typing_UpdatesTheFieldAtOnce() = runTest(main) {
        val before = screen()
        val vm = before.connect(
            FakeJoiner(redeemed = refused(ApiErrorCode.PasswordTooShort)),
            NearbyFinder(ANNAS_PC),
        )
        vm.onOpened()
        val typed = StringBuilder()
        for (key in "mb1-abc") {
            vm.onInviteChanged(typed.append(key).toString())
            assertEquals(typed.toString(), vm.form.invite)
        }
        vm.onPick((vm.nearby.value as Nearby.Found).servers.single())
        vm.onCodeChanged("4")
        assertEquals("4", vm.form.code)
        vm.onCodeChanged("48")
        assertEquals("48", vm.form.code)

        assertEquals("48", screen(before.save()).connect().form.code)
    }

    private fun screen(restored: Bundle? = null) = Screen(restored).also(screens::add)

    private fun Screen.connect(
        joiner: Joiner = FakeJoiner(),
        finder: ServerFinder = NearbyFinder(),
        downloads: DownloadsRepository = repository(FakeDownloadDb()),
    ): ConnectViewModel {
        val account = Account(connections, tokens, main)
        val local = FakeLocalNetwork(needsAsking = false)
        val factory = ConnectViewModel.factory(account, joiner, finder, local, downloads, "Pixel 9", handoffDelayMs = 0L)
        return create(factory)
    }

    private fun repository(db: FakeDownloadDb): DownloadsRepository {
        val files = folder.root.resolve("downloads").apply { mkdirs() }
        return DownloadsRepository(db, files, freeBytes = { 0 }, start = {}, scope = scope.backgroundScope)
    }

    private fun refused(code: ApiErrorCode) = Outcome.Err(AppError.Api(code))

    private fun invite(): String {
        val json = buildJsonObject {
            put("serverName", "Library")
            put("addresses", JsonArray(listOf(JsonPrimitive("media.example.net:47880"))))
            put("fingerprint", PRINT)
            put("code", INVITE_CODE)
        }
        return "mb1-" + Base64.getUrlEncoder().withoutPadding().encodeToString(json.toString().encodeToByteArray())
    }

    /**
     * The part of an activity that saves and restores view models, as ComponentActivity sets it up: attach, enable
     * saved state handles, restore, then create.
     */
    private class Screen(restored: Bundle?) : SavedStateRegistryOwner, ViewModelStoreOwner {
        private val registry = LifecycleRegistry.createUnsafe(this)
        private val controller = SavedStateRegistryController.create(this)
        override val lifecycle: Lifecycle get() = registry
        override val savedStateRegistry: SavedStateRegistry get() = controller.savedStateRegistry
        override val viewModelStore: ViewModelStore = ViewModelStore()

        init {
            controller.performAttach()
            enableSavedStateHandles()
            controller.performRestore(restored)
            registry.currentState = Lifecycle.State.CREATED
        }

        fun create(factory: ViewModelProvider.Factory): ConnectViewModel {
            val extras = MutableCreationExtras()
            extras[SAVED_STATE_REGISTRY_OWNER_KEY] = this
            extras[VIEW_MODEL_STORE_OWNER_KEY] = this
            return ViewModelProvider.create(viewModelStore, factory, extras)[ConnectViewModel::class]
        }

        /** The saved state after a trip through a parcel, as the system writes it before ending the process. */
        fun save(): Bundle {
            val out = Bundle()
            controller.performSave(out)
            val parcel = Parcel.obtain()
            try {
                parcel.writeBundle(out)
                parcel.setDataPosition(0)
                return requireNotNull(parcel.readBundle(javaClass.classLoader))
            } finally {
                parcel.recycle()
            }
        }
    }

    private companion object {
        const val PRINT = "ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34"
        const val PASSWORD = "correct horse battery"
        const val INVITE_CODE = "invite-code"
        const val TOKEN = "token-1"
        val ANNAS_PC = FoundServer("192.168.1.20:47880", PRINT, "Anna's PC", 1)

        /** Walks every key and value saved, nested bundles and lists included. */
        fun assertNoneOf(saved: Bundle, vararg secrets: String) {
            val texts = everything(saved)
            // The walk reaches the view model's own entry, so a secret in it would be found.
            assertTrue("connect" in texts && "step" in texts, "The draft wasn't found in $texts")
            for (secret in secrets) {
                val found = texts.filter { secret in it }
                assertTrue(found.isEmpty(), "Saved state holds a secret in $found")
            }
        }

        @Suppress("DEPRECATION") // Bundle.get(String) is the only way to read a value whose type isn't known.
        fun everything(value: Any?): List<String> = when (value) {
            null -> emptyList()
            is Bundle -> value.keySet().flatMap { listOf(it) + everything(value.get(it)) }
            is Iterable<*> -> value.flatMap(::everything)
            is Array<*> -> value.flatMap(::everything)
            else -> listOf(value.toString())
        }
    }
}
