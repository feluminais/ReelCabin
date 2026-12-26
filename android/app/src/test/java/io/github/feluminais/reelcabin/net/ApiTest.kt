package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.asCoroutineDispatcher
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.toList
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import kotlinx.serialization.KSerializer
import kotlinx.serialization.encoding.Decoder
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import okhttp3.mockwebserver.SocketPolicy
import org.junit.After
import org.junit.Test
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.time.Duration.Companion.seconds

class ApiTest {
    private val servers = mutableListOf<MockWebServer>()

    @After
    fun stop() {
        servers.forEach(MockWebServer::shutdown)
    }

    @Test
    fun Api_401_IsSignedOut() = runTest {
        val server = server()
        server.enqueue(MockResponse().setResponseCode(401).setBody("""{"code":"Unauthorized"}"""))
        server.enqueue(MockResponse().setResponseCode(401))
        val api = testApi(backgroundScope, server.address, token = "old-token")

        assertEquals(Outcome.Err(AppError.SignedOut), apiCall { api.get<MeReply>("me") })
        assertEquals(Outcome.Err(AppError.SignedOut), apiCall { api.get<MeReply>("me") })
    }

    @Test
    fun Api_NoRoute_IsUnreachable_WithNothingListening() = runTest {
        val api = testApi(backgroundScope, deadAddress(), deadAddress())

        assertEquals(Outcome.Err(AppError.Unreachable(nothingListens = true)), apiCall { api.get<PingReply>("ping") })
    }

    // A server that took the connection and then said nothing may only be slow.
    @Test
    fun Api_ServerThatTimesOut_IsUnreachable_ButMayBeUp() = runTest {
        val server = server()
        server.enqueue(MockResponse().setSocketPolicy(SocketPolicy.NO_RESPONSE))
        val client = PinnedClient.create(TestCertificate.fingerprint).newBuilder().readTimeout(300, TimeUnit.MILLISECONDS).build()
        val endpoint = ServerEndpoint("Test library", listOf(server.address), TestCertificate.fingerprint)
        val api = Api(endpoint, { null }, ServerLocator(FakeFinder(), TestCertificate.fingerprint, backgroundScope, reached = {}), client)

        assertEquals(Outcome.Err(AppError.Unreachable(nothingListens = false)), apiCall { api.send<PingReply>("POST", "ping") })
    }

    @Test
    fun Api_TriesAddressesInOrder() = runTest {
        val second = server()
        val third = server()
        second.enqueue(MockResponse().setBody("""{"version":1}"""))
        val api = testApi(backgroundScope, deadAddress(), second.address, third.address)

        assertEquals(PingReply(1), api.get<PingReply>("ping"))
        assertEquals(1, second.requestCount)
        assertEquals(0, third.requestCount)
    }

    @Test
    fun Api_NeverPutsTheTokenInTheUrl() = runTest {
        val server = server()
        server.enqueue(MockResponse().setBody("""{"name":"Anna","ownerName":"Owner"}"""))
        val api = testApi(backgroundScope, server.address, token = "device-token-7f3a")

        assertEquals(MeReply("Anna", "Owner"), api.get<MeReply>("me?from=1"))

        val request = server.takeRequest()
        assertFalse("device-token-7f3a" in request.requestUrl.toString())
        assertFalse("device-token-7f3a" in request.requestLine)
        assertEquals("Bearer device-token-7f3a", request.getHeader("Authorization"))
    }

    // The first read of a stored token decrypts a file, which must not happen on the caller's (main) thread.
    @Test
    fun Token_IsReadOnTheIoDispatcher() = runTest {
        val server = server()
        server.enqueue(MockResponse().setBody("""{"version":1}"""))
        val io = Executors.newSingleThreadExecutor { Thread(it, "api-io") }.asCoroutineDispatcher()
        val readOn = mutableListOf<String>()
        val api = Api(
            ServerEndpoint("Test library", listOf(server.address), TestCertificate.fingerprint),
            { "device-token".also { readOn += Thread.currentThread().name } },
            ServerLocator(FakeFinder(), TestCertificate.fingerprint, backgroundScope, reached = {}),
            io = io,
        )

        io.use { api.get<PingReply>("ping") }

        assertEquals(listOf("api-io"), readOn)
    }

    // Reading a list of thousands of titles takes long enough to drop frames on the caller's (main) thread.
    @Test
    fun AnAnswer_IsReadOnTheIoDispatcher() = runTest {
        val server = server()
        server.enqueue(MockResponse().setBody("""{"version":1}"""))
        val io = Executors.newSingleThreadExecutor { Thread(it, "api-io") }.asCoroutineDispatcher()
        val readOn = mutableListOf<String>()
        val watched = object : KSerializer<PingReply> by PingReply.serializer() {
            override fun deserialize(decoder: Decoder): PingReply {
                readOn += Thread.currentThread().name
                return PingReply.serializer().deserialize(decoder)
            }
        }
        val api = Api(
            ServerEndpoint("Test library", listOf(server.address), TestCertificate.fingerprint),
            { null },
            ServerLocator(FakeFinder(), TestCertificate.fingerprint, backgroundScope, reached = {}),
            io = io,
        )

        io.use { api.json("GET", "ping", null, watched) }

        assertEquals(listOf("api-io"), readOn.map { it.substringBefore(" @") })
    }

    @Test
    fun Events_SayWhenOpen_BeforeTheFirstEvent() = runTest {
        val server = server()
        server.enqueue(MockResponse().setBody("event: first\n\n"))
        val api = testApi(backgroundScope, server.address)
        val seen = mutableListOf<String>()

        api.events(onOpen = { seen += "open" }).map { it.name }.toList(seen)

        assertEquals(listOf("open", "first"), seen)
    }

    @Test
    fun Events_Arrive_InOrder_WithTheirData() = runTest {
        val server = server()
        server.enqueue(MockResponse().setBody("event: progress\ndata: {\"at\":1}\n\n: keep-alive\n\nevent: library\ndata: \n\n"))
        val api = testApi(backgroundScope, server.address, token = "device-token")

        assertEquals(listOf(ServerEvent("progress", """{"at":1}"""), ServerEvent("library")), api.events().toList())
        assertEquals("Bearer device-token", server.takeRequest().getHeader("Authorization"))
    }

    // A quiet stream sends only keep-alive comments, which carry no event to emit. Leaving must still end it at once.
    @Test
    fun Events_Left_EndAtOnce_AndOpenAgain() = runTest {
        val server = server()
        val quiet = "event: hello\n\n" + ":\n".repeat(20_000)
        server.enqueue(MockResponse().setBody(quiet).throttleBody(64, 1, TimeUnit.SECONDS))
        server.enqueue(MockResponse().setBody("event: again\n\n"))
        val api = testApi(backgroundScope, server.address)

        withContext(Dispatchers.Default) {
            withTimeout(10.seconds) {
                assertEquals("hello", api.events().first().name)
                assertEquals("again", api.events().first().name)
            }
        }
    }

    private fun server(): MockWebServer = httpsServer().also(servers::add)
}
