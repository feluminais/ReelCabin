package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.launch
import okhttp3.Response
import java.io.BufferedInputStream
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.net.InetAddress
import java.net.ServerSocket
import java.net.Socket
import java.net.SocketTimeoutException
import java.security.SecureRandom
import java.util.Locale
import java.util.concurrent.ConcurrentHashMap

/** URLs a player can read a file from, and the streams behind them that failed. */
public interface StreamUrls {
    /** A URL handed out and not yet released, with why its stream failed. */
    public val failures: SharedFlow<Pair<String, ApiErrorCode>>

    /** @throws IOException no loopback port could be opened. */
    public fun urlFor(fileId: Int, fileName: String): String

    /** The [n]th subtitle or audio file beside the video [fileId]. @throws IOException as [urlFor]. */
    public fun extraUrlFor(fileId: Int, n: Int, name: String): String

    /** The URL answers 404 from now on. */
    public fun release(url: String)
}

/**
 * What players read from: plain HTTP on 127.0.0.1, relayed to the server over the pinned client. So the token and the
 * certificate never reach a player or its history, and a stop or an error on the server arrives here, where the app
 * can act on it: a player left without its stream reports the file as finished instead of failing.
 *
 * Only URLs handed out and not yet released answer, each behind its own 32 random hex digits that other apps on the
 * phone can't guess. It listens only while one of those exists, on a new port each time. Bytes pass through memory only.
 *
 * Keep in step with StreamProxy.cs: the retry after a cut, the failures raised and the headers passed on decide whether
 * a dropout ends playback with its reason or shows as a finished film.
 *
 * @param onListening told true when the first URL is handed out and false when the last is released.
 */
public class StreamProxy(
    private val api: Api,
    private val onListening: (Boolean) -> Unit = {},
    private val io: CoroutineDispatcher = Dispatchers.IO,
) : StreamUrls {
    private val gate = Any()
    private val routes = ConcurrentHashMap<String, String>()
    private val random = SecureRandom()
    private var listener: Listener? = null

    // A collector that falls behind loses a failure rather than holding up the stream that had it.
    private val _failures = MutableSharedFlow<Pair<String, ApiErrorCode>>(extraBufferCapacity = FAILURES_KEPT)
    override val failures: SharedFlow<Pair<String, ApiErrorCode>> = _failures.asSharedFlow()

    override fun urlFor(fileId: Int, fileName: String): String =
        handOut("files/$fileId/stream", safeName(fileName, VIDEO_EXTENSIONS, VIDEO_FALLBACK))

    override fun extraUrlFor(fileId: Int, n: Int, name: String): String =
        handOut("files/$fileId/extras/$n", safeName(name, EXTRA_EXTENSIONS, ""))

    override fun release(url: String) {
        synchronized(gate) {
            if (routes.remove(url) != null && routes.isEmpty()) stop()
        }
    }

    // Under the gate, so a stop that found nothing left can't run past a URL handed out behind it.
    private fun handOut(route: String, name: String): String = synchronized(gate) {
        val running = listener ?: listen()
        val segment = ByteArray(SEGMENT_BYTES).also(random::nextBytes).joinToString("") { "%02x".format(Locale.ROOT, it) }
        "${running.origin}/$segment/$name".also { routes[it] = route }
    }

    // Called under the gate. The address by name: the loopback address Java picks may be one a player can't reach.
    private fun listen(): Listener {
        val server = ServerSocket(0, BACKLOG, InetAddress.getByName(LOOPBACK))
        val running = Listener(server, CoroutineScope(SupervisorJob() + io), "http://$LOOPBACK:${server.localPort}")
        listener = running
        running.scope.launch { accept(running) }
        onListening(true)
        return running
    }

    /**
     * Called under the gate, often on the main thread. Ends whatever is still open, a held re-request included, without
     * a word. Only the loopback sockets are closed here: closing a server answer reads what is left of it, and its relay
     * may be reading it. The relay's next write to its player fails and it closes its answer on its own thread.
     */
    private fun stop() {
        val running = listener ?: return
        listener = null
        running.server.close()
        running.scope.cancel()
        running.players.forEach(Socket::close)
        onListening(false)
    }

    private fun accept(running: Listener) {
        while (true) {
            val socket = try {
                running.server.accept()
            } catch (_: IOException) {
                return // stopped
            }
            running.scope.launch { serve(running, socket) }
        }
    }

    private suspend fun serve(running: Listener, socket: Socket) {
        running.players += socket
        try {
            // A player that connects and says nothing gets this long. Once it has asked, a paused one may read slowly.
            socket.soTimeout = HEAD_TIMEOUT_MS
            val input = BufferedInputStream(socket.getInputStream())
            val head = readHead(input) ?: return
            socket.soTimeout = 0
            val asker = Asker(socket, input, running.origin + head.path)
            val route = routes[asker.url]
            val out = socket.getOutputStream()
            when {
                route == null -> answer(out, NOT_FOUND)
                head.method == "HEAD" -> answerHead(out, asker, route)
                head.method != "GET" -> answer(out, METHOD_NOT_ALLOWED)
                !relay(out, asker, route, head) -> socket.setSoLinger(true, 0) // a reset, so the player can't read an end
            }
        } catch (_: IOException) {
            // The player left, which it does on every seek, or the proxy stopped. Neither is a failure of the stream.
        } finally {
            running.players -= socket
            socket.close()
        }
    }

    /** The stream route is GET only, and one byte of the file gives its length and type. */
    private suspend fun answerHead(out: OutputStream, asker: Asker, route: String) {
        val upstream = open(asker, route, "bytes=0-0", null) ?: return answer(out, BAD_GATEWAY)
        try {
            val length = rangeOf(upstream)?.total ?: upstream.header("Content-Length")
            writeHead(out, OK, typeHeaders(upstream) + listOfNotNull(length?.let { "Content-Length" to "$it" }, ACCEPT_RANGES))
        } finally {
            upstream.close()
        }
    }

    /**
     * Copies the answer until it ends, the server cuts it or the player leaves. A cut is asked for again once from the
     * byte reached. The server's refusal then says why. The two ends fail apart on purpose: a player drops its request
     * on every seek, so nothing on its side may read as the stream breaking.
     *
     * @return false when the player must not take what it got as the whole: the failure, if any, is already raised.
     */
    private suspend fun relay(out: OutputStream, asker: Asker, route: String, head: Head): Boolean {
        val first = open(asker, route, head.headers["range"], head.headers["if-range"])
        if (first == null) {
            answer(out, BAD_GATEWAY)
            return true
        }
        var current: Response = first
        try {
            writeHead(out, first.code, passedOn(first))
            val promised = rangeOf(first)
            val start = promised?.from ?: 0L
            val last = promised?.to ?: first.header("Content-Length")?.toLongOrNull()?.minus(1)
            val buffer = ByteArray(BUFFER_BYTES)
            var sent = 0L
            var asked = false
            while (true) {
                val (copied, cut) = copy(current, out, buffer)
                sent += copied
                if (!cut) return true

                // An answer that's cut before a byte arrives would go round for good.
                if (asked && copied == 0L) {
                    fail(asker, ApiErrorCode.Unreachable)
                    return false
                }
                // A cut carries no code, so asking again is the only way to learn why. If-Range makes a file replaced
                // meanwhile answer with all of it, which can't be spliced on.
                val at = start + sent
                val next = open(asker, route, "bytes=$at-${last ?: ""}", first.header("ETag")) ?: return false
                current.close()
                current = next
                asked = true
                if (next.code == PARTIAL && rangeOf(next)?.from == at) continue

                fail(asker, ApiErrorCode.FileMissing)
                return false
            }
        } finally {
            current.close()
        }
    }

    /** @return the answer, or null when there is none: the failure is raised. */
    private suspend fun open(asker: Asker, route: String, range: String?, ifRange: String?): Response? =
        when (val outcome = apiCall { api.openStream(route, range, ifRange) }) {
            is Outcome.Ok -> outcome.value
            is Outcome.Err -> {
                fail(asker, codeOf(outcome.error))
                null
            }
        }

    /**
     * A URL already released belongs to a playback that's over, and the same file may be playing again on a new one. A
     * request the player has left, as it does on every seek, fails nobody: its next request says how the stream is.
     */
    private fun fail(asker: Asker, code: ApiErrorCode) {
        if (!routes.containsKey(asker.url)) return
        if (asker.left()) {
            Log.d(TAG, "A request the player had left failed: $code")
            return
        }
        Log.w(TAG, "A stream failed: $code")
        _failures.tryEmit(asker.url to code)
    }

    /** One request from a player, on its own connection: [url] is what it asked for. */
    private class Asker(private val socket: Socket, private val input: InputStream, val url: String) {
        /**
         * Whether the player has closed its end. It sends nothing after its request, so the end of its stream, or a reset,
         * is it leaving. A read that only times out finds it still waiting.
         */
        fun left(): Boolean = try {
            socket.soTimeout = PROBE_MS
            input.read() < 0
        } catch (_: SocketTimeoutException) {
            false
        } catch (_: IOException) {
            true
        }
    }

    private class Listener(val server: ServerSocket, val scope: CoroutineScope, val origin: String) {
        val players: MutableSet<Socket> = ConcurrentHashMap.newKeySet()
    }

    private class Head(val method: String, val path: String, val headers: Map<String, String>)

    private class Range(val from: Long, val to: Long, val total: Long?)

    private companion object {
        const val TAG = "Proxy"
        const val LOOPBACK = "127.0.0.1"
        const val BACKLOG = 16
        const val SEGMENT_BYTES = 16
        const val FAILURES_KEPT = 16
        const val BUFFER_BYTES = 64 * 1024
        const val HEAD_TIMEOUT_MS = 30_000
        const val PROBE_MS = 50
        const val MOST_HEAD_BYTES = 16 * 1024
        const val OK = 200
        const val PARTIAL = 206
        const val NOT_FOUND = 404
        const val METHOD_NOT_ALLOWED = 405
        const val BAD_GATEWAY = 502
        const val VIDEO_FALLBACK = ".mkv"
        val ACCEPT_RANGES = "Accept-Ranges" to "bytes"
        val CONTENT_RANGE = Regex("""bytes (\d+)-(\d+)/(\d+|\*)""")

        // Keep in step with MediaFileRules.VideoExtensions and FileExtras.Kinds: the names a player is handed.
        val VIDEO_EXTENSIONS = setOf(
            ".mkv", ".mp4", ".avi", ".m4v", ".mov", ".wmv", ".ts", ".m2ts", ".mpg", ".mpeg", ".webm", ".flv", ".ogm", ".divx",
        )
        val EXTRA_EXTENSIONS = setOf(
            ".srt", ".ass", ".ssa", ".vtt", ".sub", ".idx", ".sup", ".mka", ".ac3", ".eac3", ".dts", ".flac", ".aac", ".mp3",
        )

        /**
         * Plain ASCII letters, digits, dots and dashes, which need no encoding in any player, and the real extension, which
         * spares a probe. Only one of [allowed]: the name comes from the server, and a player handed a playlist extension
         * would follow the links inside it to any host.
         */
        fun safeName(fileName: String, allowed: Set<String>, fallback: String): String {
            val dot = fileName.lastIndexOf('.')
            val extension = if (dot >= 0) fileName.substring(dot).lowercase(Locale.ROOT) else ""
            val kept = if (extension in allowed) plain(extension) else fallback
            // A segment of dots would be walked up by whatever cleans the URL.
            val stem = plain(if (dot >= 0) fileName.substring(0, dot) else fileName).trim('.')
            return stem.ifEmpty { "file" } + kept.takeIf { it.length > 1 }.orEmpty()
        }

        fun plain(text: String): String = text.filter { it in 'a'..'z' || it in 'A'..'Z' || it in '0'..'9' || it == '.' || it == '-' }

        /** The request line and headers, or null when the player sent something else or nothing. */
        fun readHead(input: InputStream): Head? {
            val lines = mutableListOf<String>()
            val line = StringBuilder()
            var read = 0
            var ended = false
            while (!ended) {
                val byte = input.read()
                if (byte < 0 || ++read > MOST_HEAD_BYTES) return null
                if (byte == '\n'.code) {
                    val text = line.toString().trimEnd('\r')
                    line.clear()
                    if (text.isEmpty()) ended = true else lines += text
                } else {
                    line.append(byte.toChar())
                }
            }
            val request = lines.firstOrNull()?.split(' ')?.takeIf { it.size == REQUEST_LINE_PARTS } ?: return null
            val headers = lines.drop(1).mapNotNull { header ->
                val colon = header.indexOf(':').takeIf { it > 0 } ?: return@mapNotNull null
                header.substring(0, colon).trim().lowercase(Locale.ROOT) to header.substring(colon + 1).trim()
            }.toMap()
            return Head(request[0], request[1].substringBefore('?'), headers)
        }

        private const val REQUEST_LINE_PARTS = 3

        fun rangeOf(response: Response): Range? = response.header("Content-Range")?.let(CONTENT_RANGE::matchEntire)?.let {
            Range(it.groupValues[1].toLong(), it.groupValues[2].toLong(), it.groupValues[3].toLongOrNull())
        }

        /** What a player may see of the server's answer: the body's description, and nothing that came with the request. */
        fun passedOn(response: Response): List<Pair<String, String>> = typeHeaders(response) + listOfNotNull(
            response.header("Content-Length")?.let { "Content-Length" to it },
            response.header("Content-Range")?.let { "Content-Range" to it },
            response.header("ETag")?.let { "ETag" to it },
            ACCEPT_RANGES,
        )

        // A player reads the type to decide how to treat the bytes, so a server can't call them a playlist.
        fun typeHeaders(response: Response): List<Pair<String, String>> {
            val type = response.header("Content-Type")?.substringBefore(';')?.trim()
            val safe = type?.takeIf { it.startsWith("video/", ignoreCase = true) } ?: "application/octet-stream"
            return listOf("Content-Type" to safe, "X-Content-Type-Options" to "nosniff")
        }

        fun answer(out: OutputStream, status: Int) {
            writeHead(out, status, listOf("Content-Length" to "0"))
        }

        fun writeHead(out: OutputStream, status: Int, headers: List<Pair<String, String>>) {
            val text = buildString {
                append("HTTP/1.1 ").append(status).append(' ').append(reasonOf(status)).append("\r\n")
                headers.forEach { (name, value) -> append(name).append(": ").append(value).append("\r\n") }
                // One request per connection: a player opens a new one for every seek anyway.
                append("Connection: close\r\n\r\n")
            }
            out.write(text.toByteArray(Charsets.ISO_8859_1))
            out.flush()
        }

        fun reasonOf(status: Int): String = when (status) {
            OK -> "OK"
            PARTIAL -> "Partial Content"
            NOT_FOUND -> "Not Found"
            METHOD_NOT_ALLOWED -> "Method Not Allowed"
            BAD_GATEWAY -> "Bad Gateway"
            else -> "Status"
        }

        /**
         * Copies a body until it ends or the server cuts it. A write that fails is the player leaving, and is thrown.
         *
         * @return the bytes copied, and whether the server cut the body.
         */
        fun copy(response: Response, out: OutputStream, buffer: ByteArray): Pair<Long, Boolean> {
            val body = response.body?.byteStream() ?: return 0L to false
            var copied = 0L
            while (true) {
                val read = try {
                    body.read(buffer)
                } catch (_: IOException) {
                    return copied to true
                }
                if (read < 0) return copied to false
                out.write(buffer, 0, read)
                copied += read
            }
        }

        fun codeOf(error: AppError): ApiErrorCode = when (error) {
            is AppError.Api -> error.code
            AppError.SignedOut -> ApiErrorCode.Unauthorized
            AppError.VersionMismatch -> ApiErrorCode.VersionMismatch
            is AppError.Unreachable, AppError.IdentityChanged -> ApiErrorCode.Unreachable
            is AppError.Storage, is AppError.Unknown -> ApiErrorCode.Unknown
        }
    }
}
