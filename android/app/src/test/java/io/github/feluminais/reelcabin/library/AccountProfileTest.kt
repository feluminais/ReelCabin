package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.ConnectionStore
import io.github.feluminais.reelcabin.connect.Joined
import io.github.feluminais.reelcabin.connect.MemoryTokenStore
import io.github.feluminais.reelcabin.connect.SavedConnection
import io.github.feluminais.reelcabin.downloads.DownloadSource
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.Owner
import io.github.feluminais.reelcabin.downloads.download
import io.github.feluminais.reelcabin.net.Answer
import io.github.feluminais.reelcabin.net.ApiErrorBody
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.MeReply
import io.github.feluminais.reelcabin.net.RenameAccountRequest
import io.github.feluminais.reelcabin.net.ServerEndpoint
import io.github.feluminais.reelcabin.net.TestCertificate
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.player.ProgressOutbox
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.runTest
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Rule
import org.junit.Test
import org.junit.rules.TemporaryFolder
import java.time.Instant
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

@OptIn(ExperimentalCoroutinesApi::class)
class AccountProfileTest {
    @get:Rule
    val folder = TemporaryFolder()

    private val main = UnconfinedTestDispatcher()
    private val tokens = MemoryTokenStore()
    private val connections by lazy { ConnectionStore(folder.root.resolve("connection.json")) }
    private val libraries = mutableListOf<TestLibrary>()

    @After
    fun tearDown() {
        libraries.forEach(TestLibrary::close)
    }

    @Test
    fun Sync_PullsServerRename_AndMigratesOutboxCacheAndDownloads() = runTest(main) {
        val (test, saved, account) = joined("Owner")
        val outboxes = folder.newFolder("outboxes")
        val oldOutboxFile = ProgressOutbox.fileIn(outboxes, FINGERPRINT, "Owner")
        val outbox = ProgressOutbox(test.api, oldOutboxFile, clock = { Instant.ofEpochSecond(1000) })
        outbox.save(fileId = 7, positionS = 42.0, durationS = 600.0)
        assertTrue(oldOutboxFile.exists())

        val oldCacheDir = LibraryCache.folderIn(outboxes, FINGERPRINT, "Owner")
        val cache = LibraryCache(oldCacheDir, io = main)
        val card = TitleCard(
            titleId = 1,
            kind = TitleKind.Movie,
            name = "Alien",
            year = 1979,
            offline = false,
            hidden = false,
            missing = false,
            dateAdded = "2026-01-01T00:00:00Z",
        )
        cache.titles(MediaKind.Movie).write(Answer(listOf(card), ApiJson.encodeToString(listOf(card)), tag = null))
        assertTrue(oldCacheDir.exists())

        val db = FakeDownloadDb(
            download(state = DownloadState.Done, owner = Owner("Owner", FINGERPRINT), localName = "7.mkv"),
        )
        val downloads = DownloadsRepository(db, folder.newFolder("downloads"), freeBytes = { 0 }, start = {}, scope = backgroundScope)

        lateinit var profile: AccountProfile
        val source = DownloadSource(test.api) { Owner(profile.state.value.accountName, FINGERPRINT) }
        profile = AccountProfile(
            saved,
            test.api,
            test.monitor,
            account,
            onRenamed = { oldName, newName ->
                outbox.moveTo(ProgressOutbox.fileIn(outboxes, FINGERPRINT, newName))
                cache.moveTo(LibraryCache.folderIn(outboxes, FINGERPRINT, newName))
                downloads.renameOwner(Owner(oldName, FINGERPRINT), Owner(newName, FINGERPRINT))
            },
        )

        test.routes.on("me") { json(MeReply("Andriko", "Andriko", canDownload = true)) }

        profile.sync()

        assertEquals("Andriko", profile.state.value.accountName)
        assertEquals("Andriko", profile.state.value.ownerName)
        assertNull(profile.state.value.pendingAccountName)
        assertEquals("Andriko", connections.read()!!.accountName)

        val newOutboxFile = ProgressOutbox.fileIn(outboxes, FINGERPRINT, "Andriko")
        assertTrue(newOutboxFile.exists())
        assertFalse(oldOutboxFile.exists())
        assertEquals(42.0, outbox.waiting(7)?.positionS)

        val newCacheDir = LibraryCache.folderIn(outboxes, FINGERPRINT, "Andriko")
        assertTrue(newCacheDir.exists())
        assertFalse(oldCacheDir.exists())
        val reopenedCache = LibraryCache(newCacheDir, io = main)
        assertEquals("Alien", reopenedCache.titles(MediaKind.Movie).read()?.items?.single()?.name)

        assertEquals("Andriko", db.now.single().account)
        assertEquals(Owner("Andriko", FINGERPRINT), source.owner)
        assertEquals(Owner("Andriko", FINGERPRINT), downloads.owner())
    }

    @Test
    fun Rename_SendsPutMeName_AndUpdatesSavedConnection() = runTest(main) {
        val (test, saved, account) = joined("Owner")
        val profile = AccountProfile(saved, test.api, test.monitor, account)
        test.routes.on("me/name") { json(MeReply("Andriko", "Andriko", canDownload = true)) }

        val outcome = profile.rename("  Andriko  ")

        assertEquals(RenameOutcome.Synced, outcome)
        assertEquals("Andriko", profile.state.value.accountName)
        assertNull(profile.state.value.pendingAccountName)
        assertEquals("Andriko", connections.read()!!.accountName)
        val sent = test.routes.last("me/name")
        assertEquals("PUT", sent.method)
        assertEquals(RenameAccountRequest("Andriko"), ApiJson.decodeFromString<RenameAccountRequest>(sent.body.readUtf8()))
    }

    @Test
    fun Rename_WhenTaken_ReturnsTakenAndClearsPending() = runTest(main) {
        val (test, saved, account) = joined("Owner")
        val profile = AccountProfile(saved, test.api, test.monitor, account)
        test.routes.on("me/name") {
            MockResponse().setResponseCode(409).setBody(ApiJson.encodeToString(ApiErrorBody(ApiErrorCode.NameTaken)))
        }

        val outcome = profile.rename("Anna")

        assertEquals(RenameOutcome.Taken, outcome)
        assertEquals("Owner", profile.state.value.accountName)
        assertNull(profile.state.value.pendingAccountName)
        assertNull(connections.read()!!.pendingAccountName)
    }

    @Test
    fun Rename_WhenOffline_QueuesOnDisk_AndFlushesOnSync() = runTest(main) {
        val (offline, saved, account) = joined("Owner")
        offline.server.shutdown()
        val offlineProfile = AccountProfile(saved, offline.api, offline.monitor, account)

        val queued = offlineProfile.rename("Andriko")

        assertEquals(RenameOutcome.Queued, queued)
        assertEquals("Owner", offlineProfile.state.value.accountName)
        assertEquals("Andriko", offlineProfile.state.value.pendingAccountName)
        val persisted = assertNotNull(connections.read())
        assertEquals("Andriko", persisted.pendingAccountName)

        // App reconnects with the saved pending rename on disk.
        val online = TestLibrary(this).also(libraries::add)
        online.routes.on("me/name") { json(MeReply("Andriko", "Andriko", canDownload = true)) }
        val onlineProfile = AccountProfile(persisted, online.api, online.monitor, account)

        onlineProfile.sync()

        assertEquals("Andriko", onlineProfile.state.value.accountName)
        assertNull(onlineProfile.state.value.pendingAccountName)
        assertEquals("Andriko", connections.read()!!.accountName)
        assertNull(connections.read()!!.pendingAccountName)
        assertEquals(1, online.routes.count("me/name"))
    }

    private suspend fun TestScope.joined(accountName: String): Triple<TestLibrary, SavedConnection, Account> {
        val endpoint = ServerEndpoint("Owner's library", listOf("192.168.1.20:47880"), FINGERPRINT)
        val account = Account(connections, tokens, main)
        account.save(Joined(endpoint, TestLibrary.TOKEN, accountName), "CPH2653")
        val saved = connections.read()!!
        return Triple(TestLibrary(this).also(libraries::add), saved, account)
    }

    private companion object {
        val FINGERPRINT: String = TestCertificate.fingerprint
    }
}
