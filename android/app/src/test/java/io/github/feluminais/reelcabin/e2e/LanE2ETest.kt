package io.github.feluminais.reelcabin.e2e

import io.github.feluminais.reelcabin.connect.FoundServer
import io.github.feluminais.reelcabin.connect.ServerFinder
import io.github.feluminais.reelcabin.downloads.DownloadSource
import io.github.feluminais.reelcabin.downloads.DownloadState
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.FakeDownloadDb
import io.github.feluminais.reelcabin.downloads.Owner
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.ServerEndpoint
import io.github.feluminais.reelcabin.net.ServerLocator
import io.github.feluminais.reelcabin.party.ClockPlayer
import io.github.feluminais.reelcabin.party.PartySession
import io.github.feluminais.reelcabin.party.RemotePartyService
import io.github.feluminais.reelcabin.party.SayOutcome
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.runBlocking
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.Serializable
import kotlinx.serialization.json.Json
import org.junit.After
import org.junit.Assume.assumeTrue
import org.junit.Before
import org.junit.Test
import java.io.File
import java.nio.file.Files
import java.security.MessageDigest
import kotlin.test.assertEquals
import kotlin.test.assertNull
import kotlin.test.assertTrue

/**
 * Not part of a normal run: the phone side of the end-to-end tests that `scripts/Test-E2E.ps1` runs. The phone's own
 * download queue and watch-together seat talk over TLS to the real sharing server, which the script starts on 127.0.0.1
 * in place of the home network (`LanHost` in ReelCabin.Server.Tests). Without `REELCABIN_E2E_DIR` every test is skipped.
 */
class LanE2ETest {
    private val scope = CoroutineScope(SupervisorJob() + Dispatchers.Default)
    private lateinit var server: ServerInfo
    private lateinit var dir: File
    private lateinit var api: Api

    @Before
    fun connect() {
        val shared = System.getenv(DIR_VARIABLE)
        assumeTrue("Run by scripts/Test-E2E.ps1, which sets $DIR_VARIABLE.", !shared.isNullOrEmpty())
        dir = File(shared!!)
        server = JSON.decodeFromString(File(dir, "server.json").readText())
        val endpoint = ServerEndpoint(server.serverName, listOf(server.address), server.fingerprint)
        api = Api(endpoint, { server.token }, ServerLocator(NoDiscovery, server.fingerprint, scope, reached = {}))
    }

    @After
    fun close() {
        scope.cancel()
    }

    @Test
    fun aFilmDownloadsWhole() = runBlocking {
        val db = FakeDownloadDb()
        val folder = Files.createTempDirectory("reelcabin-e2e-downloads").toFile()
        val source = DownloadSource(api, Owner(server.account, server.fingerprint))
        lateinit var downloads: DownloadsRepository
        downloads = DownloadsRepository(db, folder, freeBytes = { Long.MAX_VALUE / 4 }, start = {
            // What the system's job does once it runs.
            scope.launch { downloads.runQueue(source) }
        }, scope = scope)

        assertNull(downloads.enqueue(source, server.titleId, listOf(server.fileId)))

        val done = withTimeout(TIMEOUT_MS) {
            downloads.all.first { rows ->
                rows.any { it.fileId == server.fileId && it.state !in setOf(DownloadState.Queued, DownloadState.Running) }
            }
        }.single { it.fileId == server.fileId }
        assertEquals(DownloadState.Done, done.state, "Ended as ${done.state}, ${done.reason}")
        val file = checkNotNull(downloads.localFile(server.fileId))
        assertEquals(server.sizeBytes, file.length())
        assertEquals(server.sha256, sha256(file))
    }

    @Test
    fun aRoomThePhoneStartsIsJoinedByThePcAndStarts() = runBlocking {
        val monitor = ConnectionMonitor(api)
        scope.launch { monitor.run() }
        val session = PartySession(
            RemotePartyService(api, monitor, scope),
            scope,
            System::currentTimeMillis,
            System::currentTimeMillis,
            Dispatchers.Default,
        )
        val player = ClockPlayer(System::currentTimeMillis)
        scope.launch {
            // What the built-in player does with a file the room asks for.
            session.opens.collect { open ->
                if (session.attach(open.fileId, player)) {
                    val start = checkNotNull(session.startFor(player))
                    player.load(start.startS, playing = !start.paused)
                }
            }
        }
        scope.launch {
            while (isActive) {
                player.runTo(System.currentTimeMillis())
                delay(TICK_MS)
            }
        }

        assertNull(session.start(server.fileId), "The phone couldn't open a room")

        val joined = withTimeout(TIMEOUT_MS) {
            session.state.first { now -> now?.room?.members?.any { it.name == server.desktopName } == true }
        }
        assertTrue(joined!!.room.members.single { it.name == server.desktopName }.isHost.not())

        session.send(PartyCommandKind.Start)
        withTimeout(TIMEOUT_MS) {
            session.state.first { now ->
                val room = now?.room ?: return@first false
                room.started && room.playing && room.members.single { it.name == server.desktopName }.state == MemberState.Playing
            }
        }
        withTimeout(TIMEOUT_MS) {
            while (!File(dir, "desktop.log").readText().contains("player play")) delay(TICK_MS)
        }

        assertEquals(SayOutcome.Said, session.say("Hello"))
        val answer = "Heard: Hello"
        withTimeout(TIMEOUT_MS) {
            session.chat.state.first { chat -> chat?.lines?.any { it.name == server.desktopName && it.text == answer } == true }
        }
        session.leave()
    }

    @Serializable
    private data class ServerInfo(
        val address: String,
        val fingerprint: String,
        val serverName: String,
        val account: String,
        val token: String,
        val titleId: Int,
        val fileId: Int,
        val sizeBytes: Long,
        val sha256: String,
        val desktopName: String,
    )

    // The script gives the address: no search on the network.
    private object NoDiscovery : ServerFinder {
        override suspend fun find(fingerprint: String?): List<FoundServer> = emptyList()
    }

    private companion object {
        const val DIR_VARIABLE = "REELCABIN_E2E_DIR"
        const val TIMEOUT_MS = 30_000L
        const val TICK_MS = 200L
        val JSON = Json { ignoreUnknownKeys = true }

        fun sha256(file: File): String =
            MessageDigest.getInstance("SHA-256").digest(file.readBytes()).joinToString("") { "%02x".format(it) }
    }
}
