package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.library.eventually
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.net.httpsServer
import io.github.feluminais.reelcabin.net.testApi
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.launch
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.Response
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.RecordedRequest
import okhttp3.mockwebserver.SocketPolicy
import okio.Buffer
import org.junit.After
import org.junit.Test
import java.net.Socket
import java.net.URI
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.atomic.AtomicInteger
import kotlin.test.assertContentEquals
import kotlin.test.assertEquals
import kotlin.test.assertNotNull
import kotlin.test.assertNull
import kotlin.test.assertTrue

/** A playback at a lower quality through the loopback proxy, against servers that try to lead the player elsewhere. */
class QualityRelayTest {
    private val asked: MutableList<String> = CopyOnWriteArrayList()
    private val count = AtomicInteger()

    /** Takes the request and which one it is, from 1. */
    @Volatile
    private var answer: (RecordedRequest, Int) -> MockResponse = { _, _ -> MockResponse().setBody("part") }

    private val server: MockWebServer = httpsServer().also {
        it.dispatcher = object : Dispatcher() {
            override fun dispatch(request: RecordedRequest): MockResponse {
                asked += "${request.method} ${request.path}"
                return answer(request, count.incrementAndGet())
            }
        }
    }
    private val player = OkHttpClient.Builder().retryOnConnectionFailure(false).build()
    private val worlds = mutableListOf<World>()

    @After
    fun tearDown() {
        answer = { _, _ -> MockResponse() }
        worlds.forEach { it.proxy.release(it.url) }
        server.shutdown()
    }

    @Test
    fun APlaylistOfOurs_ReachesThePlayer() = runTest {
        answer = { _, _ -> MockResponse().setHeader("Content-Type", "text/html").setBody(PLAYLIST) }
        val world = world()

        play(world.folder + "index.m3u8").use {
            assertEquals(OK, it.code)
            assertEquals("application/vnd.apple.mpegurl", it.header("Content-Type"))
            assertEquals(PLAYLIST, it.body?.string())
        }
        assertEquals(listOf("GET /api/v1/quality/$SESSION/index.m3u8"), asked)
    }

    // The player would follow it, to a host the phone reaches and the server may not.
    @Test
    fun AServerThatNamesAnotherHost_GetsNoPlayerToFollowIt() = runTest {
        listOf(
            "http://192.168.1.1/admin.ts",
            "file:///data/data/a.db",
            "../../files/1/stream",
            "#EXT-X-KEY:METHOD=AES-128,URI=\"http://a/k\"",
        ).forEach { line ->
            answer = { _, _ -> MockResponse().setBody("#EXTM3U\n#EXTINF:4,\n$line\n") }
            val world = world()

            play(world.folder + "index.m3u8").use { assertEquals(BAD_GATEWAY, it.code, line) }

            eventually { world.failures.isNotEmpty() }
            assertEquals(listOf(world.url to ApiErrorCode.BadRequest), world.failures, line)
        }
    }

    @Test
    fun APlaylistWithoutEnd_IsRefused() = runTest {
        answer = { _, _ -> MockResponse().setBody("#EXTM3U\n" + "#EXTINF:4,\n0.m4s\n".repeat(200_000)) }
        val world = world()

        play(world.folder + "index.m3u8").use { assertEquals(BAD_GATEWAY, it.code) }
    }

    // A redirect is no answer of the API's, wherever it points.
    @Test
    fun AServerThatRedirects_IsNotFollowed() = runTest {
        answer = { request, _ ->
            if (request.path?.endsWith("elsewhere") == true) {
                MockResponse().setBody("part")
            } else {
                MockResponse().setResponseCode(FOUND).setHeader("Location", "/elsewhere")
            }
        }
        val world = world()

        play(world.folder + "0.m4s").use { assertEquals(BAD_GATEWAY, it.code) }

        assertTrue(asked.none { "elsewhere" in it }, "$asked")
    }

    @Test
    fun ANameItDoesNotKnow_IsNotAskedFor() = runTest {
        val world = world()

        val names = listOf("0.vtt", "00.m4s", "../../../me", "..%2F..%2Fme", "%2e%2e/me", "0.m4s/me", "", "index.m3u8/", "init.mp4.ass")
        names.forEach { name ->
            assertEquals("HTTP/1.1 404 Not Found", rawly(world.folder, name), name)
        }

        assertEquals(emptyList(), asked)
    }

    @Test
    fun OnlyTheFolderHandedOut_Answers() = runTest {
        val world = world()

        play(world.folder.replace(SEGMENT, "/${"0".repeat(HEX_LENGTH)}/") + "0.m4s").use { assertEquals(NOT_FOUND, it.code) }

        assertEquals(emptyList(), asked)
    }

    @Test
    fun TheTypeIsNamedHere() = runTest {
        answer = { _, _ ->
            MockResponse().setHeader("Content-Type", "application/vnd.apple.mpegurl").addHeader("X-Echo", TOKEN).setBody("part")
        }
        val world = world()

        val types = listOf("init.mp4", "3.m4s", "0.ass").map { name ->
            play(world.folder + name).use {
                assertEquals("nosniff", it.header("X-Content-Type-Options"))
                assertNull(it.header("X-Echo"))
                it.header("Content-Type")
            }
        }

        assertEquals(listOf<String?>("video/mp4", "video/mp4", "application/octet-stream"), types)
        assertEquals(listOf("init.mp4", "3.m4s", "0.ass").map { "GET /api/v1/quality/$SESSION/$it" }, asked)
    }

    @Test
    fun APartThatIsCut_ComesOutWhole() = runTest {
        answer = { _, n ->
            val whole = MockResponse().setBody(Buffer().write(PART))
            if (n == 1) whole.setSocketPolicy(SocketPolicy.DISCONNECT_DURING_RESPONSE_BODY) else whole
        }
        val world = world()

        assertContentEquals(PART, play(world.folder + "3.m4s").use { it.body?.bytes() })

        assertEquals(2, asked.size)
        assertEquals(emptyList(), world.failures)
    }

    // Made again, the part may be another one: the player must not take the two halves for a whole.
    @Test
    fun APartThatComesBackOtherwise_IsNoWhole() = runTest {
        answer = { _, n ->
            if (n == 1) {
                MockResponse().setBody(Buffer().write(PART)).setSocketPolicy(SocketPolicy.DISCONNECT_DURING_RESPONSE_BODY)
            } else {
                MockResponse().setBody(Buffer().write(PART.copyOf(PART.size - 1)))
            }
        }
        val world = world()

        val read = play(world.folder + "3.m4s").use { runCatching { it.body?.bytes() } }

        assertTrue(read.isFailure)
        eventually { world.failures == listOf(world.url to ApiErrorCode.Unreachable) }
    }

    @Test
    fun NoPlaceFree_IsAskedAgain() = runTest {
        answer = { _, n -> if (n == 1) refusal(ApiErrorCode.QualityBusy) else MockResponse().setBody("part") }
        val world = world()

        assertEquals("part", play(world.folder + "3.m4s").use { it.body?.string() })

        assertEquals(emptyList(), world.failures)
    }

    @Test
    fun ASubtitleThatFails_LeavesTheFilmAlone() = runTest {
        answer = { _, _ -> refusal(ApiErrorCode.NotFound) }
        val world = world()

        play(world.folder + "0.ass").use { assertEquals(BAD_GATEWAY, it.code) }
        assertEquals(emptyList(), world.failures)

        play(world.folder + "0.m4s").use { assertEquals(BAD_GATEWAY, it.code) }
        eventually { world.failures == listOf(world.url to ApiErrorCode.NotFound) }
    }

    @Test
    fun AReleasedPlayback_IsClosedOnTheServer_AndAnswersNoMore() = runTest {
        val world = world()

        world.proxy.releaseQuality(world.folder).join()
        world.proxy.releaseQuality(world.folder).join()

        assertEquals(listOf("DELETE /api/v1/quality/$SESSION"), asked)
        play(world.folder + "0.m4s").use { assertEquals(NOT_FOUND, it.code) }
    }

    @Test
    fun ReleasingTheFilm_ClosesItsPlayback() = runTest {
        val world = world()

        world.proxy.release(world.url)

        eventually { asked.toList() == listOf("DELETE /api/v1/quality/$SESSION") }
    }

    @Test
    fun ASessionNameThatIsNone_IsRefused() = runTest {
        val world = world()

        listOf("../../me", "a/b", "").forEach { assertNull(world.proxy.qualityUrlFor(world.url, it), it) }
        assertNull(world.proxy.qualityUrlFor("http://127.0.0.1:1/other", SESSION))
    }

    private fun TestScope.world(): World {
        val proxy = StreamProxy(testApi(backgroundScope, server.address, token = TOKEN))
        return World(proxy, backgroundScope).also(worlds::add)
    }

    private class World(val proxy: StreamProxy, scope: CoroutineScope) {
        val url = proxy.urlFor(FILE_ID, "Heat.mkv")
        val folder = assertNotNull(proxy.qualityUrlFor(url, SESSION))
        val failures: MutableList<Pair<String, ApiErrorCode>> = CopyOnWriteArrayList()

        init {
            scope.launch(start = CoroutineStart.UNDISPATCHED) { proxy.failures.collect { failures += it } }
        }
    }

    private suspend fun play(url: String): Response = withContext(Dispatchers.IO) {
        player.newCall(Request.Builder().url(url).build()).execute()
    }

    /** The status line for a path sent as it stands: an HTTP client would tidy it up. */
    private suspend fun rawly(folder: String, name: String): String? = withContext(Dispatchers.IO) {
        val uri = URI(folder)
        Socket(uri.host, uri.port).use { socket ->
            socket.getOutputStream().write("GET ${uri.path}$name HTTP/1.1\r\nHost: ${uri.host}\r\n\r\n".toByteArray(Charsets.ISO_8859_1))
            socket.getInputStream().bufferedReader(Charsets.ISO_8859_1).readLine()
        }
    }

    private fun refusal(code: ApiErrorCode) =
        MockResponse().setResponseCode(if (code == ApiErrorCode.QualityBusy) UNAVAILABLE else NOT_FOUND).setBody("""{"code":"$code"}""")

    private companion object {
        const val FILE_ID = 7
        const val SESSION = "0123456789abcdef0123456789abcdef"
        const val TOKEN = "device-token-value"
        const val HEX_LENGTH = 32
        const val OK = 200
        const val FOUND = 302
        const val NOT_FOUND = 404
        const val BAD_GATEWAY = 502
        const val UNAVAILABLE = 503
        const val PLAYLIST = "#EXTM3U\n#EXT-X-VERSION:7\n#EXTINF:4.000,\n0.m4s\n#EXT-X-ENDLIST\n"
        val PART = ByteArray(200_000) { (it % 251).toByte() }
        val SEGMENT = Regex("/[0-9a-f]{32}/")
    }
}
