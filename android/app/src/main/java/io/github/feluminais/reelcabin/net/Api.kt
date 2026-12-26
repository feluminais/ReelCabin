package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.core.Log
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.channelFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.suspendCancellableCoroutine
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import kotlinx.serialization.DeserializationStrategy
import kotlinx.serialization.Serializable
import kotlinx.serialization.SerializationException
import kotlinx.serialization.json.JsonElement
import kotlinx.serialization.serializer
import okhttp3.Call
import okhttp3.Callback
import okhttp3.Connection
import okhttp3.EventListener
import okhttp3.HttpUrl.Companion.toHttpUrlOrNull
import okhttp3.MediaType.Companion.toMediaType
import okhttp3.OkHttpClient
import okhttp3.Request
import okhttp3.RequestBody
import okhttp3.RequestBody.Companion.toRequestBody
import okhttp3.Response
import okio.BufferedSource
import java.io.Closeable
import java.io.IOException
import java.net.InetAddress
import java.util.concurrent.TimeUnit
import java.util.concurrent.atomic.AtomicBoolean
import kotlin.coroutines.cancellation.CancellationException
import kotlin.coroutines.resume
import kotlin.coroutines.resumeWithException
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlin.time.TimeSource

/**
 * One server: where to reach it and the certificate to pin.
 *
 * [addresses] are host and port with no scheme, in the order to try them. IPv6 literals are in brackets.
 * [fingerprint] is the SHA-256 of the server's certificate in hex.
 */
@Serializable
public data class ServerEndpoint(
    public val serverName: String,
    public val addresses: List<String>,
    public val fingerprint: String,
) {
    public companion object {
        public const val FINGERPRINT_LENGTH: Int = 64

        /** For text from an invite or a file, which promise nothing, and which a pin must be able to read. */
        public fun isFingerprint(text: String?): Boolean =
            text != null && text.length == FINGERPRINT_LENGTH && text.all { it in '0'..'9' || it in 'a'..'f' || it in 'A'..'F' }
    }
}

/** An answer as the server sent it. [tag] stands for this very answer, and is null when the server gives none. */
public class Answer<T>(public val value: T, public val text: String, public val tag: String?)

/**
 * Talks to one server over a client that trusts its pinned certificate and nothing else. The token is asked for per
 * request and travels only in the Authorization header.
 *
 * Keep in step with ApiClient.cs: the order addresses are tried in, when a failure moves on to the next one and when
 * the locator is asked decide whether a request is ever sent twice and whether a moved server is found.
 */
public class Api(
    endpoint: ServerEndpoint,
    private val token: () -> String?,
    private val locator: ServerLocator,
    client: OkHttpClient = PinnedClient.create(endpoint.fingerprint),
    private val io: CoroutineDispatcher = Dispatchers.IO,
) {
    private val http: OkHttpClient = client.newBuilder().eventListenerFactory { call ->
        call.request().tag(Opened::class.java)?.call = call
        Watch.of(call)
    }.build()

    // A PC that sleeps or loses power sends no goodbye. Two missed keep-alives end the events.
    private val eventsHttp: OkHttpClient = http.newBuilder().readTimeout(SILENCE_LIMIT_S, TimeUnit.SECONDS).build()

    // A malformed address can only come from a bad invite, and the others may still work.
    private val roots: MutableList<String> = endpoint.addresses.mapNotNull(::rootOf).toMutableList()

    @Volatile
    private var working: String? = null

    /** Where the server last answered, or null before it has or when that is a name and not an address. */
    public val serverAddress: InetAddress?
        get() = working?.toHttpUrlOrNull()?.host?.takeIf(ADDRESS::matches)?.let(InetAddress::getByName)

    private val listening = AtomicBoolean(false)

    /**
     * @throws ApiException the server refused.
     * @throws ServerUnreachableException no address gave a usable answer in time.
     * @throws IdentityChangedException an address showed another certificate and none passed the pin.
     */
    public suspend inline fun <reified T> get(route: String): T = json("GET", route, null, serializer<T>())

    /** As [get], for an answer kept with its [tag]. Null when the server still has that very answer. */
    public suspend fun <T> getNewer(route: String, deserializer: DeserializationStrategy<T>, tag: String?): Answer<T>? {
        val (text, newTag) = logged(GET, route) {
            exchange(http, REQUEST_TIMEOUT, { root ->
                val request = request(GET, root + route, null)
                if (tag == null) request else request.newBuilder().header("If-None-Match", tag).build()
            }) { response ->
                response.use { if (it.code == NOT_MODIFIED) null else checkNotNull(it.body).string() to it.header("ETag") }
            }
        } ?: return null
        return Answer(decode(text, deserializer), text, newTag)
    }

    /** For a request whose answer matters. [body] is a @Serializable object or a JsonElement. Throws as [get]. */
    public suspend inline fun <reified T> send(method: String, route: String, body: Any? = null): T =
        json(method, route, body, serializer<T>())

    /**
     * Waits for the headers only, so the body runs as long as the caller reads it. The caller closes the response. A
     * range past the end comes back as 416, for the player to read. A [range] that makes no sense is left out, as a
     * server would ignore it. Throws as [get].
     */
    public suspend fun openStream(route: String, range: String?, ifRange: String?): Response = logged(GET, route) {
        exchange(http, STREAM_HEADERS_TIMEOUT, { root ->
            request(GET, root + route, null).newBuilder().apply {
                if (range != null && RANGE.matches(range)) header("Range", range)
                if (ifRange != null) header("If-Range", ifRange)
            }.build()
        }) { it }
    }

    /** Has [read] take what it wants of an answer's body, on OkHttp's thread. Cancelling ends its read. Throws as [get]. */
    public suspend fun <T> readStream(route: String, read: (BufferedSource) -> T): T = logged(GET, route) {
        exchange(http, STREAM_HEADERS_TIMEOUT, { root -> request(GET, root + route, null) }) { response ->
            response.use { read(checkNotNull(it.body).source()) }
        }
    }

    /**
     * The server's events, for as long as the connection lasts. The flow ending means the connection dropped
     * or went quiet. Only one may be open: the server ends a device's older connection when it opens a new one.
     *
     * [onOpen] runs once the server has taken the connection, before any event: the server sends its headers at once
     * and may then say nothing for a long while.
     */
    public fun events(onOpen: () -> Unit = {}): Flow<ServerEvent> = channelFlow {
        check(listening.compareAndSet(false, true)) { "Events are already open." }
        try {
            val opened = Opened()
            val response = logged(GET, EVENTS) {
                exchange(eventsHttp, REQUEST_TIMEOUT, { root ->
                    request(GET, root + EVENTS, null).newBuilder().tag(Opened::class.java, opened).build()
                }) { it }
            }
            try {
                onOpen()
            } catch (e: Throwable) {
                response.close()
                throw e
            }
            // The read blocks between lines, where a collector that leaves can't reach it.
            val reading = launch(io) { readEvents(response) { send(it) } }
            reading.invokeOnCompletion { response.close() }
            try {
                reading.join()
            } finally {
                // Closing the socket ends a read that is waiting at once. The reader then closes the response itself.
                opened.call?.cancel()
            }
        } finally {
            listening.set(false)
        }
    }

    private suspend fun readEvents(response: Response, emit: suspend (ServerEvent) -> Unit) {
        val source = checkNotNull(response.body).source()
        var name: String? = null
        var data = ""
        while (true) {
            val line = source.nextLine() ?: break
            if (line.isEmpty()) {
                val ended = name?.let { ServerEvent(it, data) }
                name = null
                data = ""
                if (ended != null) emit(ended)
            } else if (line.startsWith(EVENT_FIELD)) {
                name = line.substring(EVENT_FIELD.length).trim()
            } else if (line.startsWith(DATA_FIELD)) {
                data = line.substring(DATA_FIELD.length).trim()
            }
        }
    }

    @PublishedApi
    internal suspend fun <T> json(method: String, route: String, body: Any?, deserializer: DeserializationStrategy<T>): T {
        val content = body?.let { encode(it).toRequestBody(JSON) }
        val text = logged(method, route) {
            exchange(http, REQUEST_TIMEOUT, { root -> request(method, root + route, content) }) { response ->
                response.use { checkNotNull(it.body).string() }
            }
        }
        return decode(text, deserializer)
    }

    // A list of thousands of titles would hold up the caller's thread, which is the main one for a page.
    private suspend fun <T> decode(text: String, deserializer: DeserializationStrategy<T>): T = withContext(io) {
        try {
            // A route that answers with nothing reads as an empty object, which is what Unit takes.
            ApiJson.decodeFromString(deserializer, text.ifBlank { "{}" })
        } catch (e: SerializationException) {
            throw ServerUnreachableException(e)
        } catch (e: IllegalArgumentException) {
            throw ServerUnreachableException(e)
        }
    }

    /**
     * Runs [block], and logs it when it fails: the route without its query, which can hold a search, how long it took
     * and what failed, for a shared log to show what came before "Can't reach".
     */
    private suspend fun <T> logged(method: String, route: String, block: suspend () -> T): T {
        val started = TimeSource.Monotonic.markNow()
        try {
            return block()
        } catch (e: CancellationException) {
            throw e
        } catch (e: Exception) {
            val took = started.elapsedNow().inWholeMilliseconds
            val what = when (e) {
                is ApiException -> "refused, ${e.code}"
                is ServerUnreachableException -> "unreachable${if (e.nothingListens) ", nothing listens" else ""}, ${Log.kinds(e.cause)}"
                else -> Log.kinds(e)
            }
            Log.w(TAG, "$method ${route.substringBefore('?')} failed after $took ms: $what")
            throw e
        }
    }

    private fun encode(body: Any): String = when (body) {
        is JsonElement -> body.toString()
        else -> ApiJson.encodeToString(ApiJson.serializersModule.serializer(body.javaClass), body)
    }

    private fun request(method: String, url: String, body: RequestBody?): Request {
        val builder = Request.Builder().url(url).method(method, body ?: if (method == GET) null else EMPTY)
        token()?.let { builder.header("Authorization", "Bearer $it") }
        return builder.build()
    }

    /**
     * Tries the addresses in turn under one time limit. It moves on only from a failure to connect, so a request the
     * server may have acted on is never sent twice. Then, for a request that never arrived or a read, which may be
     * asked twice, it asks the locator where the server is and tries that.
     */
    // Each way a request fails is its own exception the caller tells apart, decided in the order ApiClient.cs decides.
    @Suppress("ThrowsCount")
    private suspend fun <T> exchange(
        client: OkHttpClient,
        within: Duration,
        build: (String) -> Request,
        read: (Response) -> T,
    ): T {
        val saved = pass(client, inTryOrder(), within, found = false, build, read)
        saved.result?.let { return it.value }

        if (!saved.serverMayBeUp || saved.isRead) {
            val again = pass(client, locator.locate().mapNotNull(::rootOf), within, found = true, build, read)
            again.result?.let { return it.value }
            // A found address that reaches something slow says as little as a saved one that does. Its certificate being
            // wrong says nothing: anyone on the network can answer a search.
            if (again.serverMayBeUp) throw ServerUnreachableException(again.failure)
        }

        if (saved.serverMayBeUp) throw ServerUnreachableException(saved.failure)

        // A dead address says nothing either way: away from home the home address is always dead, and waiting for it to
        // agree would keep anyone from hearing that the certificate was replaced.
        if (saved.wrongIdentity) throw IdentityChangedException()
        // No address took a connection: the one case ApiClient.cs reports as Unreachable, so the events learn of it.
        throw ServerUnreachableException(saved.failure, nothingListens = true)
    }

    /** One pass over some addresses. A refusal by a server that answered is thrown. */
    private suspend fun <T> pass(
        client: OkHttpClient,
        roots: List<String>,
        within: Duration,
        found: Boolean,
        build: (String) -> Request,
        read: (Response) -> T,
    ): Attempt<T> {
        val attempt = Attempt<T>()
        val deadline = TimeSource.Monotonic.markNow() + within
        for (root in roots) {
            val watch = Watch()
            // Building reads the token, and its first read decrypts a file: never on the caller's thread.
            val request = withContext(io) { build(root) }.newBuilder().tag(Watch::class.java, watch).build()
            attempt.isRead = request.method == GET
            val left = -deadline.elapsedNow()
            // Null when the time ran out.
            val outcome = if (left.isPositive()) once(client, request, left, root, found, read) else null

            outcome?.getOrNull()?.let {
                attempt.result = it
                return attempt
            }

            val failure = outcome?.exceptionOrNull()
            attempt.failure = failure
            attempt.wrongIdentity = attempt.wrongIdentity || failure.isPinMismatch()
            // After the time is up nobody can tell: the request may have been waiting for an answer or still connecting.
            attempt.serverMayBeUp = failure == null || watch.connected
            if (attempt.serverMayBeUp) break
        }
        return attempt
    }

    /** One address: the answer, a failure to reach it, or null when [within] ran out first. */
    private suspend fun <T> once(
        client: OkHttpClient,
        request: Request,
        within: Duration,
        root: String,
        found: Boolean,
        read: (Response) -> T,
    ): Result<Got<T>>? =
        try {
            withContext(io) {
                withTimeoutOrNull(within) {
                    val value = client.newCall(request).await { response ->
                        answered(root, found)
                        if (response.isSuccessful || response.code == RANGE_NOT_SATISFIABLE || response.code == NOT_MODIFIED) {
                            read(response)
                        } else {
                            throw response.use { refusal(it) }
                        }
                    }
                    Result.success(Got(value))
                }
            }
        } catch (e: IOException) {
            Result.failure(e)
        }

    // It answered, so the pin passed. A found address goes first from now on, and the locator is told so it is kept.
    private fun answered(root: String, found: Boolean) {
        working = root
        if (!found) return
        synchronized(roots) {
            roots.remove(root)
            roots.add(0, root)
        }
        root.removePrefix(SCHEME).removeSuffix(API_PATH).let(locator::reached)
    }

    private fun inTryOrder(): List<String> {
        val first = working
        return synchronized(roots) { roots.sortedBy { it != first } }
    }

    private class Attempt<T> {
        var result: Got<T>? = null
        var failure: Throwable? = null
        var serverMayBeUp: Boolean = false
        var wrongIdentity: Boolean = false
        var isRead: Boolean = false
    }

    private class Got<T>(val value: T)

    /** The call that opened the events, which only its own cancel can end while a read waits. */
    private class Opened {
        @Volatile
        var call: Call? = null
    }

    /** Whether a call got as far as a connection: before that, the server can't have seen the request. */
    private class Watch : EventListener() {
        @Volatile
        var connected: Boolean = false

        override fun connectionAcquired(call: Call, connection: Connection) {
            connected = true
        }

        companion object {
            fun of(call: Call): EventListener = call.request().tag(Watch::class.java) ?: NONE
        }
    }

    private companion object {
        const val GET = "GET"
        const val TAG = "Api"
        const val EVENTS = "events"
        const val SCHEME = "https://"
        const val API_PATH = "/api/v1/"
        const val EVENT_FIELD = "event:"
        const val DATA_FIELD = "data:"
        const val NOT_MODIFIED = 304
        const val RANGE_NOT_SATISFIABLE = 416
        const val SILENCE_LIMIT_S = 45L
        val REQUEST_TIMEOUT = 10.seconds

        // The stream route opens the file before any header leaves, and a drive that has to spin up takes a while.
        val STREAM_HEADERS_TIMEOUT = 30.seconds
        val JSON = "application/json; charset=utf-8".toMediaType()
        val EMPTY: RequestBody = ByteArray(0).toRequestBody(null)

        // An IPv4 or IPv6 address, which needs no name lookup.
        val ADDRESS = Regex("""[\d.]+|[\da-f:.]*:[\da-f:.]*""")
        val RANGE = Regex("""bytes=(\d+-\d*|-\d+)(, ?(\d+-\d*|-\d+))*""")
    }
}

/** The API's root URL at [address], host and port with no scheme, or null when that makes no URL. */
internal fun rootOf(address: String): String? =
    "https://$address/api/v1/".takeIf { address.isNotEmpty() && it.toHttpUrlOrNull()?.encodedPath == "/api/v1/" }

/** What a refusal means: the code it carries, or, with none, a server a person can only try again later. */
private fun refusal(response: Response): Exception {
    val error = try {
        response.body?.string()?.let { ApiJson.decodeFromString<ApiErrorBody>(it) }
    } catch (_: SerializationException) {
        null
    } catch (_: IllegalArgumentException) {
        null
    }
    return when {
        response.code == UNAUTHORIZED -> ApiException(error?.meaning ?: ApiErrorCode.Unauthorized)
        error != null -> ApiException(error.meaning)
        else -> ServerUnreachableException()
    }
}

private fun Throwable?.isPinMismatch(): Boolean =
    generateSequence(this) { it.cause }.any { it is PinMismatchException }

/** The next line, or null when the connection ended, broke or went quiet. */
private fun BufferedSource.nextLine(): String? =
    try {
        readUtf8Line()
    } catch (_: IOException) {
        null
    }

/**
 * Runs the call, hands the response to [handle] on OkHttp's thread and gives back what it returns. Cancelling cancels
 * the call, and a response that comes back to a cancelled caller is closed.
 */
internal suspend fun <T> Call.await(handle: (Response) -> T): T = suspendCancellableCoroutine { continuation ->
    continuation.invokeOnCancellation { cancel() }
    enqueue(object : Callback {
        override fun onFailure(call: Call, e: IOException) {
            continuation.resumeWithException(e)
        }

        override fun onResponse(call: Call, response: Response) {
            val result = try {
                handle(response)
            } catch (e: Exception) {
                response.close()
                continuation.resumeWithException(e)
                return
            }
            continuation.resume(result) { _, value, _ -> (value as? Closeable)?.close() }
        }
    })
}

private const val UNAUTHORIZED = 401
