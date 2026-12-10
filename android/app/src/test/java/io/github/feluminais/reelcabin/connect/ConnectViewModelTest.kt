package io.github.feluminais.reelcabin.connect

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.Owner
import io.github.feluminais.reelcabin.downloads.bytes
import io.github.feluminais.reelcabin.downloads.download
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.FakeFinder
import io.github.feluminais.reelcabin.net.ServerEndpoint
import io.github.feluminais.reelcabin.net.TestCertificate
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.net.httpsServer
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.StandardTestDispatcher
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.advanceUntilIdle
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runCurrent
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import kotlinx.serialization.json.JsonArray
import kotlinx.serialization.json.JsonPrimitive
import kotlinx.serialization.json.buildJsonObject
import kotlinx.serialization.json.put
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import org.junit.After
import org.junit.Before
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.util.Base64
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNull
import kotlin.test.assertTrue

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class ConnectViewModelTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val tokens = MemoryTokenStore()
    private val connections by lazy { ConnectionStore(folder.root.resolve("connection.json")) }
    private val servers = mutableListOf<MockWebServer>()

    private val viewModels = TestViewModels()

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        viewModels.clear()
        Dispatchers.resetMain()
        servers.forEach(MockWebServer::shutdown)
    }

    // Refused, Connect says what was refused and what to do, and an invite to an internet address still works.
    @Test
    fun LocalNetworkRefused_ShowsTheHint_AndKeepsInvite() = runTest(main) {
        val finder = NearbyFinder(nearby("Anna's PC"))
        val joiner = FakeJoiner(redeemed = Outcome.Err(AppError.Api(ApiErrorCode.PasswordTooShort)))
        val vm = viewModel(joiner, finder, FakeLocalNetwork(needsAsking = true))
        val events = mutableListOf<ConnectEvent>()
        backgroundScope.launch { vm.events.toList(events) }

        vm.onOpened()
        vm.onInviteChanged(invite(listOf("media.example.net:47880")))
        vm.onLocalNetworkAnswer(granted = false)

        assertEquals(listOf<ConnectEvent>(ConnectEvent.AskLocalNetwork), events)
        assertEquals(Nearby.Refused, vm.nearby.value)
        assertEquals(0, finder.searches)
        assertEquals(invite(listOf("media.example.net:47880")), vm.form.value.invite)

        vm.onContinue()

        assertEquals(ConnectStep.NewPassword, vm.step.value)
        assertEquals(listOf<String?>(null), joiner.passwords)
        assertEquals("Library", vm.serverName.value)
    }

    // A scanned code holds the whole invite, so there is nothing to press after it.
    @Test
    fun ScannedInvite_GoesOnWithoutContinue() = runTest(main) {
        val joiner = FakeJoiner(redeemed = Outcome.Err(AppError.Api(ApiErrorCode.PasswordTooShort)))
        val vm = viewModel(joiner)
        vm.onOpened()

        vm.onInviteScanned(invite(listOf("media.example.net:47880")))

        assertEquals(invite(listOf("media.example.net:47880")), vm.form.value.invite)
        assertEquals(ConnectStep.NewPassword, vm.step.value)
        assertEquals("Library", vm.serverName.value)
    }

    @Test
    fun ScannedText_ThatIsNoInvite_SaysSo() = runTest(main) {
        val vm = viewModel()
        vm.onOpened()

        vm.onInviteScanned("https://example.com")

        assertEquals(ConnectStep.Start, vm.step.value)
        assertEquals(ConnectMessage.NotAnInvite, vm.notice.value?.message)
        assertNull(vm.handoff.value)
    }

    @Test
    fun ScannedInvite_ShowsConnectingThenAcceptedHandoff_BeforePassword() {
        val scheduled = StandardTestDispatcher()
        Dispatchers.setMain(scheduled)
        runTest(scheduled) {
            val joiner = FakeJoiner(redeemed = Outcome.Err(AppError.Api(ApiErrorCode.PasswordTooShort)))
            val vm = viewModels.add(
                ConnectViewModel(
                    Account(connections, tokens, scheduled),
                    joiner,
                    NearbyFinder(),
                    FakeLocalNetwork(needsAsking = false),
                    repository(FakeDownloadDb()),
                    "Pixel 9",
                    handoffDelayMs = 480L,
                ),
            )
            runCurrent()
            vm.onOpened()
            runCurrent()

            vm.onInviteScanned(invite(listOf("media.example.net:47880")))
            runCurrent()

            assertEquals(ConnectHandoff("Library", fromQrScan = true, HandoffPhase.Connecting), vm.handoff.value)
            assertEquals(ConnectStep.Start, vm.step.value)

            advanceTimeBy(480L)
            runCurrent()
            assertEquals(ConnectHandoff("Library", fromQrScan = true, HandoffPhase.Accepted), vm.handoff.value)
            assertEquals(ConnectStep.Start, vm.step.value)

            advanceTimeBy(480L)
            advanceUntilIdle()
            assertNull(vm.handoff.value)
            assertEquals(ConnectStep.NewPassword, vm.step.value)
            assertEquals("Library", vm.serverName.value)
        }
    }

    @Test
    fun ScannedInvite_ErrorClearsHandoffImmediately() {
        val scheduled = StandardTestDispatcher()
        Dispatchers.setMain(scheduled)
        runTest(scheduled) {
            val joiner = FakeJoiner(redeemed = Outcome.Err(AppError.Unreachable()))
            val vm = viewModels.add(
                ConnectViewModel(
                    Account(connections, tokens, scheduled),
                    joiner,
                    NearbyFinder(),
                    FakeLocalNetwork(needsAsking = false),
                    repository(FakeDownloadDb()),
                    "Pixel 9",
                    handoffDelayMs = 480L,
                ),
            )
            runCurrent()
            vm.onOpened()
            runCurrent()

            vm.onInviteScanned(invite(listOf("media.example.net:47880")))
            runCurrent()

            assertNull(vm.handoff.value)
            assertEquals(ConnectStep.Start, vm.step.value)
            assertEquals(ConnectMessage.Unreachable, vm.notice.value?.message)
        }
    }

    @Test
    fun ScannerThatWontOpen_PointsToPasting() = runTest(main) {
        val vm = viewModel()
        vm.onOpened()

        vm.onScanFailed()

        assertEquals(ConnectMessage.ScanFailed, vm.notice.value?.message)
    }

    @Test
    fun InviteWithAPrivateAddress_AsksFirst_AndGoesOnWhenRefused() = runTest(main) {
        val joiner = FakeJoiner(redeemed = Outcome.Err(AppError.Api(ApiErrorCode.WrongPassword)))
        val vm = viewModel(joiner, localNetwork = FakeLocalNetwork(needsAsking = true))
        val events = mutableListOf<ConnectEvent>()
        backgroundScope.launch { vm.events.toList(events) }
        vm.onOpened()
        vm.onLocalNetworkAnswer(granted = false)

        vm.onInviteChanged(invite(listOf("192.168.1.20:47880", "media.example.net:47880")))
        vm.onContinue()

        assertEquals(2, events.size)
        assertTrue(joiner.passwords.isEmpty())
        assertTrue(vm.busy.value)

        vm.onLocalNetworkAnswer(granted = false)

        assertEquals(ConnectStep.KnownPassword, vm.step.value)
        assertFalse(vm.busy.value)
        assertEquals(Nearby.Refused, vm.nearby.value)
    }

    // Allowed in the app's settings, the list fills when the viewer comes back.
    @Test
    fun Refused_ThenAllowedInSettings_SearchesOnReturn() = runTest(main) {
        val finder = NearbyFinder(nearby("Anna's PC"))
        val localNetwork = FakeLocalNetwork(needsAsking = true)
        val vm = viewModel(finder = finder, localNetwork = localNetwork)
        vm.onOpened()
        vm.onLocalNetworkAnswer(granted = false)

        vm.onResumed()
        assertEquals(Nearby.Refused, vm.nearby.value)

        localNetwork.needsAsking = false
        vm.onResumed()

        assertEquals(1, finder.searches)
        assertEquals(listOf("Anna's PC"), (vm.nearby.value as Nearby.Found).servers.map { it.name })
    }

    @Test
    fun Left_GoesBackToTheStart_AndSearches() = runTest(main) {
        Account(connections, tokens, main).save(Joined(ServerEndpoint("Library", listOf("a:1"), PRINT), "token-1", "Anna"), "Pixel 9")
        val finder = NearbyFinder(nearby("Anna's PC"))
        val vm = viewModel(finder = finder)
        assertEquals(ConnectStep.Connected, vm.step.value)

        Account(connections, tokens, main).signOut()
        vm.onLeft()
        vm.onOpened()

        assertEquals(ConnectStep.Start, vm.step.value)
        assertNull(vm.connected.value)
        assertEquals(1, finder.searches)
    }

    @Test
    fun LocalAddress_IsToldByItsText() {
        listOf("192.168.1.20:47880", "10.0.0.5:1", "127.0.0.1:47880", "[fd00::20]:47880", "[fe80::1]:47880", "pc.local:47880")
            .forEach { assertTrue(isLocalAddress(it), it) }
        listOf("media.example.net:47880", "8.8.8.8:47880", "[2001:db8::1]:47880", "999.1.1.1:47880", "[zz::1]:1")
            .forEach { assertFalse(isLocalAddress(it), it) }
    }

    @Test
    fun LocalNetworkGranted_Searches() = runTest(main) {
        val finder = NearbyFinder(nearby("Zed's PC", "192.168.1.21:47880"), nearby(null), nearby("anna's PC"))
        val vm = viewModel(finder = finder, localNetwork = FakeLocalNetwork(needsAsking = true))

        vm.onOpened()
        vm.onLocalNetworkAnswer(granted = true)

        val found = vm.nearby.value as Nearby.Found
        // Only servers that wait for a new device have a name. The list is in name order.
        assertEquals(listOf("anna's PC", "Zed's PC"), found.servers.map { it.name })
    }

    @Test
    fun Code_WithASpace_IsAccepted() = runTest(main) {
        val paired = Invite.decode(invite(listOf("192.168.1.20:47880")))!!
        val joiner = FakeJoiner(paired = Outcome.Ok(paired), redeemed = Outcome.Err(AppError.Api(ApiErrorCode.WrongPassword)))
        val vm = viewModel(joiner, NearbyFinder(nearby("Anna's PC", "192.168.1.20:47880")))
        vm.onOpened()
        vm.onPick((vm.nearby.value as Nearby.Found).servers.single())

        vm.onCodeChanged("48151")
        vm.onContinue()
        assertEquals(Notice(ConnectMessage.EnterCode), vm.notice.value)
        assertTrue(joiner.pairs.isEmpty())

        vm.onCodeChanged(" 481 516 ")
        assertNull(vm.notice.value)
        vm.onContinue()

        assertEquals(listOf("192.168.1.20:47880" to "481516"), joiner.pairs)
        assertEquals(ConnectStep.KnownPassword, vm.step.value)
        assertNull(vm.notice.value)
    }

    @Test
    fun WrongCode_EmptiesTheCode_AndSaysSo() = runTest(main) {
        val joiner = FakeJoiner(paired = Outcome.Err(AppError.Api(ApiErrorCode.WrongCode)))
        val vm = viewModel(joiner, NearbyFinder(nearby("Anna's PC")))
        vm.onOpened()
        vm.onPick((vm.nearby.value as Nearby.Found).servers.single())

        vm.onCodeChanged("481516")
        vm.onContinue()

        assertEquals(Notice(ConnectMessage.WrongCode), vm.notice.value)
        assertEquals("", vm.form.value.code)
        assertEquals(ConnectStep.Code, vm.step.value)
    }

    @Test
    fun Redeem_SavesConnectionAndToken() = runTest(main) {
        val server = httpsServer().also(servers::add)
        server.enqueue(MockResponse().setResponseCode(400).setBody("""{"code":"PasswordTooShort"}"""))
        server.enqueue(MockResponse().setBody("""{"token":"token-1","name":"Anna"}"""))
        val vm = viewModel(ServerJoiner(FakeFinder(), backgroundScope))
        vm.onOpened()

        vm.onInviteChanged(invite(listOf(server.address), TestCertificate.fingerprint))
        vm.onContinue()
        vm.step.first { it == ConnectStep.NewPassword }
        vm.onPasswordChanged("correct horse")
        vm.onRepeatChanged("correct horse")
        vm.onContinue()
        vm.step.first { it == ConnectStep.Connected }

        val endpoint = ServerEndpoint("Library", listOf(server.address), TestCertificate.fingerprint)
        assertEquals(SavedConnection(endpoint, "Anna", "Pixel 9"), connections.read())
        assertEquals("token-1", tokens.read())
        assertFalse("token-1" in folder.root.resolve("connection.json").readText())
        assertEquals(Connected("Library", "Anna"), vm.connected.value)
        assertEquals("", vm.form.value.password)

        val ask = server.takeRequest()
        assertEquals("/api/v1/invites/redeem", ask.path)
        assertEquals("""{"code":"invite-code","deviceName":"Pixel 9"}""", ask.body.readUtf8())
        assertEquals("""{"code":"invite-code","password":"correct horse","deviceName":"Pixel 9"}""", server.takeRequest().body.readUtf8())
    }

    @Test
    fun SavedConnection_OpensConnected() = runTest(main) {
        Account(connections, tokens, main).save(Joined(ServerEndpoint("Library", listOf("a:1"), PRINT), "token-1", "Anna"), "Pixel 9")

        val vm = viewModel()

        assertEquals(ConnectStep.Connected, vm.step.value)
        assertEquals(Connected("Library", "Anna"), vm.connected.value)
    }

    @Test
    fun NewPassword_TooShortOrDifferent_IsNotSent() = runTest(main) {
        val joiner = FakeJoiner(redeemed = Outcome.Err(AppError.Api(ApiErrorCode.PasswordTooShort)))
        val vm = viewModel(joiner)
        vm.onOpened()
        vm.onInviteChanged(invite(listOf("media.example.net:47880")))
        vm.onContinue()

        vm.onPasswordChanged("123456789")
        vm.onRepeatChanged("123456789")
        vm.onContinue()
        assertEquals(Notice(ConnectMessage.PasswordTooShort), vm.notice.value)

        vm.onPasswordChanged("1234567890")
        vm.onRepeatChanged("1234567891")
        vm.onContinue()
        assertEquals(Notice(ConnectMessage.PasswordsDiffer), vm.notice.value)
        assertEquals("", vm.form.value.repeat)

        assertEquals(listOf<String?>(null), joiner.passwords)
    }

    // Signed out by the server, then back as the same account on the same server: the downloads play again.
    @Test
    fun SameAccountAgain_Unlocks() = runTest(main) {
        val kept = downloadsFolder().resolve("7.mkv").apply { writeBytes(bytes(1000)) }
        val db = FakeDownloadDb(
            download(fileId = 7, state = DownloadState.Locked, doneBytes = 1000, owner = ANNA, localName = kept.name),
            download(fileId = 8, state = DownloadState.Locked, doneBytes = 300, owner = ANNA),
        )
        val downloads = repository(db)
        val vm = viewModel(FakeJoiner(redeemed = Outcome.Ok(joined("Anna"))), downloads = downloads)
        vm.onOpened()

        vm.onInviteChanged(invite(listOf("media.example.net:47880")))
        vm.onContinue()

        assertEquals(ConnectStep.Connected, vm.step.value)
        assertEquals(listOf(DownloadState.Done, DownloadState.Paused), db.now.map { it.state })
        assertEquals(kept, downloads.localFile(7))
    }

    @Test
    fun OtherAccount_MustDeleteFirst() = runTest(main) {
        val kept = downloadsFolder().resolve("7.mkv").apply { writeBytes(bytes(1000)) }
        val db = FakeDownloadDb(download(fileId = 7, state = DownloadState.Locked, doneBytes = 1000, owner = ANNA, localName = kept.name))
        val vm = viewModel(FakeJoiner(redeemed = Outcome.Ok(joined("Bob"))), downloads = repository(db))
        vm.onOpened()

        vm.onInviteChanged(invite(listOf("media.example.net:47880")))
        vm.onContinue()

        assertEquals(Notice(ConnectMessage.OtherDownloads), vm.notice.value)
        assertEquals(ConnectStep.Start, vm.step.value)
        assertNull(connections.read())
        assertTrue(kept.exists())
        // Spent, the invite can't be sent again. Only deleting goes on.
        vm.onBack()
        vm.onContinue()
        assertEquals(ConnectStep.Start, vm.step.value)

        vm.onDeleteDownloads()

        vm.step.first { it == ConnectStep.Connected }
        assertEquals(Connected("Library", "Bob"), vm.connected.value)
        assertEquals(emptyList(), db.now)
        assertFalse(kept.exists())
    }

    private fun TestScope.viewModel(
        joiner: Joiner = FakeJoiner(),
        finder: ServerFinder = NearbyFinder(),
        localNetwork: LocalNetworkAccess = FakeLocalNetwork(needsAsking = false),
        downloads: DownloadsRepository = repository(FakeDownloadDb()),
    ) = viewModels.add(
        ConnectViewModel(Account(connections, tokens, main), joiner, finder, localNetwork, downloads, "Pixel 9"),
    )

    private fun TestScope.repository(db: FakeDownloadDb) =
        DownloadsRepository(db, downloadsFolder(), freeBytes = { 0 }, start = {}, scope = backgroundScope)

    private fun downloadsFolder() = folder.root.resolve("downloads").apply { mkdirs() }

    private fun joined(accountName: String) =
        Joined(ServerEndpoint("Library", listOf("media.example.net:47880"), PRINT), "token-1", accountName)

    private fun nearby(name: String?, address: String = "192.168.1.20:47880") = FoundServer(address, PRINT, name, 1)

    private fun invite(addresses: List<String>, fingerprint: String = PRINT): String {
        val json = buildJsonObject {
            put("serverName", "Library")
            put("addresses", JsonArray(addresses.map(::JsonPrimitive)))
            put("fingerprint", fingerprint)
            put("code", "invite-code")
        }
        return "mb1-" + Base64.getUrlEncoder().withoutPadding().encodeToString(json.toString().encodeToByteArray())
    }

    private class FakeJoiner(
        private val paired: Outcome<InvitePayload> = Outcome.Err(AppError.Unreachable()),
        private val redeemed: Outcome<Joined> = Outcome.Err(AppError.Unreachable()),
    ) : Joiner {
        val pairs = mutableListOf<Pair<String, String>>()
        val passwords = mutableListOf<String?>()

        override suspend fun pair(address: String, code: String): Outcome<InvitePayload> {
            pairs += address to code
            return paired
        }

        override suspend fun redeem(invite: InvitePayload, password: String?, deviceName: String): Outcome<Joined> {
            passwords += password
            return redeemed
        }
    }

    private class NearbyFinder(private vararg val servers: FoundServer) : ServerFinder {
        var searches = 0

        override suspend fun find(fingerprint: String?): List<FoundServer> {
            searches++
            return servers.toList()
        }
    }

    private class FakeLocalNetwork(var needsAsking: Boolean) : LocalNetworkAccess {
        override fun needsAsking(): Boolean = needsAsking
    }

    private companion object {
        const val PRINT = "ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34ab12cd34"
        val ANNA = Owner("Anna", PRINT)
    }
}
