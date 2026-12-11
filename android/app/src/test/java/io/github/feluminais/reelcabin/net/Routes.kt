package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.Fixtures
import okhttp3.mockwebserver.Dispatcher
import okhttp3.mockwebserver.MockResponse
import okhttp3.mockwebserver.RecordedRequest
import java.util.concurrent.CopyOnWriteArrayList
import java.util.concurrent.TimeUnit

/**
 * Answers a MockWebServer by path, so a test doesn't depend on the order of requests to different routes. Each path
 * gives its answers in turn and repeats the last. A path with none is 404. [requests] are every request, in order.
 */
internal class Routes : Dispatcher() {
    private val answers = mutableMapOf<String, ArrayDeque<() -> MockResponse>>()
    val requests: MutableList<RecordedRequest> = CopyOnWriteArrayList()

    /** [path] is under /api/v1/, without the query. */
    fun on(path: String, answer: () -> MockResponse): Routes {
        synchronized(answers) { answers.getOrPut(API + path) { ArrayDeque() }.addLast(answer) }
        return this
    }

    /** Gives [next] in turn from now on, the last one for good, whatever was set before. */
    fun replace(path: String, vararg next: () -> MockResponse) {
        synchronized(answers) { answers[API + path] = ArrayDeque(next.toList()) }
    }

    fun count(path: String): Int = requests.count { it.requestUrl?.encodedPath == API + path }

    fun last(path: String): RecordedRequest = requests.last { it.requestUrl?.encodedPath == API + path }

    override fun dispatch(request: RecordedRequest): MockResponse {
        requests += request
        val answer = synchronized(answers) {
            val queue = answers[request.requestUrl?.encodedPath] ?: return MockResponse().setResponseCode(NOT_FOUND)
            if (queue.size > 1) queue.removeFirst() else queue.first()
        }
        return answer()
    }

    private companion object {
        const val API = "/api/v1/"
        const val NOT_FOUND = 404
    }
}

internal fun ping(version: Int = 1): MockResponse = MockResponse().setBody("""{"version":$version}""")

/** An events stream that sends [frames] and then stays open, saying nothing. */
internal fun openEvents(frames: String = ""): MockResponse =
    MockResponse().setBody(frames + ":\n".repeat(20_000)).throttleBody(64, 1, TimeUnit.SECONDS)

internal fun unauthorized(): MockResponse = MockResponse().setResponseCode(401).setBody("""{"code":"Unauthorized"}""")

internal fun notFound(): MockResponse = MockResponse().setResponseCode(404).setBody("""{"code":"NotFound"}""")

/** The desktop's sample of [type] (tests/fixtures/api/<type>.json), as a reply body. */
internal fun fixture(type: String): String = Fixtures.file("api/$type.json").readText()

/** A list holding the sample of [type]. */
internal fun fixtureList(type: String): String = "[${fixture(type)}]"
