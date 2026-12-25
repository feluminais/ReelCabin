package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiJson
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.Routes
import io.github.feluminais.reelcabin.net.address
import io.github.feluminais.reelcabin.net.httpsServer
import io.github.feluminais.reelcabin.net.testApi
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Runnable
import kotlinx.coroutines.delay
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeout
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.MockWebServer
import java.util.concurrent.atomic.AtomicInteger
import kotlin.coroutines.CoroutineContext
import kotlin.time.Duration.Companion.milliseconds
import kotlin.time.Duration.Companion.seconds

/** A library on a MockWebServer that answers by [routes]. The monitor isn't running: a test starts it if it needs it. */
internal class TestLibrary(scope: TestScope) {
    val routes: Routes = Routes()
    val server: MockWebServer = httpsServer().also { it.dispatcher = routes }
    val api: Api = testApi(scope.backgroundScope, server.address, token = TOKEN)
    val monitor: ConnectionMonitor = ConnectionMonitor(api, scope.testScheduler.timeSource)
    val library: LibraryRepository = LibraryRepository(api, monitor, scope.backgroundScope)

    fun close() {
        server.shutdown()
    }

    companion object {
        const val TOKEN = "device-token"
    }
}

internal fun json(body: String): MockResponse = MockResponse().setBody(body)

internal inline fun <reified T> json(value: T): MockResponse = MockResponse().setBody(ApiJson.encodeToString(value))

/** Runs the work off the test's main thread, and counts how often it is given some. */
internal class CountingDispatcher : CoroutineDispatcher() {
    val used = AtomicInteger()

    override fun dispatch(context: CoroutineContext, block: Runnable) {
        used.incrementAndGet()
        Dispatchers.Default.dispatch(context, block)
    }
}

/** Real time for work on other threads, such as a request, to show that it doesn't happen. */
internal suspend fun realWait() {
    withContext(Dispatchers.Default) { delay(300.milliseconds) }
}

/** Waits in real time, for work on other threads, until [condition] holds. */
internal suspend fun eventually(condition: () -> Boolean) {
    withContext(Dispatchers.Default) {
        withTimeout(5.seconds) {
            while (!condition()) delay(10.milliseconds)
        }
    }
}
