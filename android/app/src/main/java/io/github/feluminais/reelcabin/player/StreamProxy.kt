package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.QualityNames
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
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

/** Hands out the folders of films at a lower quality. */
public interface QualityUrls {
    /**
     * The folder of a playback of the film behind [url] at a lower quality, ending in a slash. Its playlist and subtitles
     * stand in it under the names they have on the server. Its failures come under [url], and it goes with [url].
     *
     * @return null when [url] isn't handed out, or [session] can't be the name of a playback.
     */
    public fun qualityUrlFor(url: String, session: String): String?

    /** The folder answers 404 from now on. The job ends once the server has closed the playback, or couldn't be told. */
    public fun releaseQuality(folder: String): Job
}

/**
 * What players read from: plain HTTP on 127.0.0.1, relayed to the server over the pinned client. So the token and the
 * certificate never reach a player or its history, and a stop or an error on the server arrives here, where the app
 * can act on it: a player left without its stream reports the file as finished instead of failing.
 *
 * Only URLs handed out and not yet released answer, each behind its own 32 random hex digits that other apps on the
 * phone can't guess. It listens only while one of those exists, on a new port each time. Bytes pass through memory only.
 * A film at a lower quality is a folder of files instead, which [QualityRelay] answers for.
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
) : StreamUrls, QualityUrls {
    private val gate = Any()
    private val routes = ConcurrentHashMap<String, String>()
    private val folders = ConcurrentHashMap<String, QualityFolder>()
    private val quality = QualityRelay(api, isOut = { folders.containsKey(it.address) }, fail = ::failFolder)

    // Outlives the listener: a playback is closed on the server after the last URL here is gone.
    private val closing = CoroutineScope(SupervisorJob() + io)
    private val random = SecureRandom()
    private var listener: Listener? = null

    // A collector that falls behind loses a failure rather than holding up the stream that had it.
    private val _failures = MutableSharedFlow<Pair<String, ApiErrorCode>>(extraBufferCapacity = FAILURES_KEPT)
    override val failures: SharedFlow<Pair<String, ApiErrorCode>> = _failures.asSharedFlow()

    override fun urlFor(fileId: Int, fileName: String): String =
        handOut("files/$fileId/stream", safeName(fileName, VIDEO_EXTENSIONS, VIDEO_FALLBACK))

    override fun extraUrlFor(fileId: Int, n: Int, name: String): String =
        handOut("files/$fileId/extras/$n", safeName(name, EXTRA_EXTENSIONS, ""))

    override fun qualityUrlFor(url: String, session: String): String? = synchronized(gate) {
        val running = listener?.takeIf { routes.containsKey(url) && QualityNames.isSession(session) } ?: return null
        "${running.origin}/${segment()}/".also { folders[it] = QualityFolder(it, url, session) }
    }

    override fun releaseQuality(folder: String): Job {
        val gone = folders.remove(folder) ?: return Job().apply { complete() }
        // The server ends one by itself when nobody asks for more of it, so its answer changes nothing.
        return closing.launch { apiCall { api.send<Unit>("DELETE", gone.route) } }
    }

    override fun release(url: String) {
        folders.values.filter { it.url == url }.forEach { releaseQuality(it.address) }
        synchronized(gate) {
            if (routes.remove(url) != null && routes.isEmpty()) stop()
        }
    }

    // Under the gate, so a stop that found nothing left can't run past a URL handed out behind it.
    private fun handOut(route: String, name: String): String = synchronized(gate) {
        val running = listener ?: listen()
        "${running.origin}/${segment()}/$name".also { routes[it] = route }
    }

    private fun segment(): String =
        ByteArray(SEGMENT_BYTES).also(random::nextBytes).joinToString("") { "%02x".format(Locale.ROOT, it) }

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
            val head = ProxyHttp.readHead(input) ?: return
            socket.soTimeout = 0
            val asker = Asker(socket, input, running.origin + head.path)
            // A reset, so the player can't read an end.
            if (!answer(socket.getOutputStream(), asker, head)) socket.setSoLinger(true, 0)
        } catch (_: IOException) {
            // The player left, which it does on every seek, or the proxy stopped. Neither is a failure of the stream.
        } finally {
            running.players -= socket
            socket.close()
        }
    }

    /** @return false when the player must not take what it got as the whole: the failure, if any, is already raised. */
    private suspend fun answer(out: OutputStream, asker: Asker, head: ProxyHttp.Head): Boolean {
        val route = routes[asker.url]
        val name = asker.url.substringAfterLast('/')
        val folder = folders[asker.url.removeSuffix(name)]
        if (route != null && head.method == "GET") return relay(out, asker, route, head)
        if (folder != null && head.method == "GET") return quality.serve(out, asker, folder, name)
        when {
            route != null && head.method == "HEAD" -> answerHead(out, asker, route)
            route != null || folder != null -> ProxyHttp.answer(out, ProxyHttp.METHOD_NOT_ALLOWED)
            else -> ProxyHttp.answer(out, ProxyHttp.NOT_FOUND)
        }
        return true
    }

    /** The stream route is GET only, and one byte of the file gives its length and type. */
    private suspend fun answerHead(out: OutputStream, asker: Asker, route: String) {
        val upstream = open(asker, route, "bytes=0-0", null) ?: return ProxyHttp.answer(out, ProxyHttp.BAD_GATEWAY)
        try {
            val length = rangeOf(upstream)?.total ?: upstream.header("Content-Length")
            val headers = typeHeaders(upstream) + listOfNotNull(length?.let { "Content-Length" to "$it" }, ACCEPT_RANGES)
            ProxyHttp.writeHead(out, ProxyHttp.OK, headers)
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
    private suspend fun relay(out: OutputStream, asker: Asker, route: String, head: ProxyHttp.Head): Boolean {
        val first = open(asker, route, head.headers["range"], head.headers["if-range"])
        if (first == null) {
            ProxyHttp.answer(out, ProxyHttp.BAD_GATEWAY)
            return true
        }
        var current: Response = first
        try {
            ProxyHttp.writeHead(out, first.code, passedOn(first))
            val promised = rangeOf(first)
            val start = promised?.from ?: 0L
            val last = promised?.to ?: first.header("Content-Length")?.toLongOrNull()?.minus(1)
            val buffer = ByteArray(ProxyHttp.BUFFER_BYTES)
            var sent = 0L
            var asked = false
            while (true) {
                val (copied, cut) = ProxyHttp.copy(current, out, buffer)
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
                if (next.code == ProxyHttp.PARTIAL && rangeOf(next)?.from == at) continue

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
        if (routes.containsKey(asker.url)) fail(asker, asker.url, code)
    }

    // One already released is a quality the viewer has left.
    private fun failFolder(asker: Asker, folder: QualityFolder, code: ApiErrorCode) {
        if (folders.containsKey(folder.address)) fail(asker, folder.url, code)
    }

    private fun fail(asker: Asker, url: String, code: ApiErrorCode) {
        if (asker.left()) {
            Log.d(TAG, "A request the player had left failed: $code")
            return
        }
        Log.w(TAG, "A stream failed: $code")
        _failures.tryEmit(url to code)
    }

    private class Listener(val server: ServerSocket, val scope: CoroutineScope, val origin: String) {
        val players: MutableSet<Socket> = ConcurrentHashMap.newKeySet()
    }

    private class Range(val from: Long, val to: Long, val total: Long?)

    private companion object {
        const val TAG = "Proxy"
        const val LOOPBACK = "127.0.0.1"
        const val BACKLOG = 16
        const val SEGMENT_BYTES = 16
        const val FAILURES_KEPT = 16
        const val HEAD_TIMEOUT_MS = 30_000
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
            return listOf("Content-Type" to safe, ProxyHttp.NO_SNIFFING)
        }
    }
}

/** One request from a player, on its own connection: [url] is what it asked for. */
internal class Asker(private val socket: Socket, private val input: InputStream, val url: String) {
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

    private companion object {
        const val PROBE_MS = 50
    }
}

/** The code a player's failure has for [error]. */
internal fun codeOf(error: AppError): ApiErrorCode = when (error) {
    is AppError.Api -> error.code
    AppError.SignedOut -> ApiErrorCode.Unauthorized
    AppError.VersionMismatch -> ApiErrorCode.VersionMismatch
    is AppError.Unreachable, AppError.IdentityChanged -> ApiErrorCode.Unreachable
    is AppError.Storage, is AppError.Unknown -> ApiErrorCode.Unknown
}
