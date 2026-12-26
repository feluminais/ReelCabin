package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.QualityNames
import io.github.feluminais.reelcabin.net.QualityPlaylist
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.delay
import java.io.OutputStream
import kotlin.time.Duration.Companion.seconds
import kotlin.time.TimeSource

/**
 * One playback at a lower quality. [address] is what the player sees, ending in a slash. [url] is the film's own URL.
 * [session] is the server's name for the playback, checked to be nothing but letters and digits.
 */
internal class QualityFolder(val address: String, val url: String, private val session: String) {
    val route: String get() = "quality/$session"

    /** [name] is one that [QualityNames] knows. */
    fun routeOf(name: String): String = "$route/$name"
}

/**
 * Relays a playback at a lower quality. A player gets a playlist that this checked line by line, and nothing beside it
 * but the parts and subtitles [QualityNames] knows.
 *
 * Keep in step with StreamProxy.Quality.cs.
 *
 * @param isOut whether the player may still ask for the folder.
 * @param fail says why a playback failed.
 */
internal class QualityRelay(
    private val api: Api,
    private val isOut: (QualityFolder) -> Boolean,
    private val fail: (Asker, QualityFolder, ApiErrorCode) -> Unit,
) {
    /** @return false when the player must not take what it got as the whole. The failure is already raised. */
    suspend fun serve(out: OutputStream, asker: Asker, folder: QualityFolder, name: String): Boolean {
        val type = typeOf(name)
        return when {
            name == QualityNames.PLAYLIST -> {
                playlist(out, asker, folder)
                true
            }
            type == null -> {
                ProxyHttp.answer(out, ProxyHttp.NOT_FOUND)
                true
            }
            else -> piece(out, asker, folder, name, type)
        }
    }

    private suspend fun playlist(out: OutputStream, asker: Asker, folder: QualityFolder) {
        val text = ask(asker, folder, QualityNames.PLAYLIST) {
            api.readStream(folder.routeOf(QualityNames.PLAYLIST)) { body ->
                if (body.request(MOST_PLAYLIST_BYTES + 1)) "" else body.readUtf8()
            }
        } ?: return ProxyHttp.answer(out, ProxyHttp.BAD_GATEWAY)
        val safe = QualityPlaylist.check(text)?.encodeToByteArray()
        if (safe == null) {
            fail(asker, folder, ApiErrorCode.BadRequest)
            return ProxyHttp.answer(out, ProxyHttp.BAD_GATEWAY)
        }
        val headers = listOf("Content-Type" to "application/vnd.apple.mpegurl", "Content-Length" to "${safe.size}", ProxyHttp.NO_SNIFFING)
        ProxyHttp.writeHead(out, ProxyHttp.OK, headers)
        out.write(safe)
    }

    private suspend fun piece(out: OutputStream, asker: Asker, folder: QualityFolder, name: String, type: String): Boolean {
        val open = suspend { api.openStream(folder.routeOf(name), range = null, ifRange = null) }
        val first = ask(asker, folder, name, open)
        if (first == null) {
            ProxyHttp.answer(out, ProxyHttp.BAD_GATEWAY)
            return true
        }
        val length = first.header("Content-Length")
        val headers = listOfNotNull("Content-Type" to type, length?.let { "Content-Length" to it }, ProxyHttp.NO_SNIFFING)
        val buffer = ByteArray(ProxyHttp.BUFFER_BYTES)
        val (sent, cut) = first.use {
            ProxyHttp.writeHead(out, ProxyHttp.OK, headers)
            ProxyHttp.copy(it, out, buffer)
        }
        if (!cut) return true

        // As for the file itself: a cut has no reason with it, and asking again gets one.
        val again = ask(asker, folder, name, open) ?: return false
        val whole = again.use { it.header("Content-Length") == length && !ProxyHttp.copy(it, out, buffer, skip = sent).second }
        if (!whole) failUnlessSubtitle(asker, folder, name, ApiErrorCode.Unreachable)
        return whole
    }

    /**
     * Asks the server, and goes on asking while it has no place free: a viewer who comes back from a long pause waits a
     * little for one.
     *
     * @return the answer, or null when there is none: the failure is already raised.
     */
    private suspend fun <T : Any> ask(asker: Asker, folder: QualityFolder, name: String, call: suspend () -> T): T? {
        val started = TimeSource.Monotonic.markNow()
        while (true) {
            val code = when (val outcome = apiCall(call)) {
                is Outcome.Ok -> return outcome.value
                is Outcome.Err -> codeOf(outcome.error)
            }
            if (code != ApiErrorCode.QualityBusy || started.elapsedNow() >= BUSY_LIMIT || !isOut(folder) || asker.left()) {
                failUnlessSubtitle(asker, folder, name, code)
                return null
            }
            delay(ASK_AGAIN_AFTER)
        }
    }

    // A film goes on without one of its subtitles.
    private fun failUnlessSubtitle(asker: Asker, folder: QualityFolder, name: String, code: ApiErrorCode) {
        if (!QualityNames.isSubtitle(name)) fail(asker, folder, code)
    }

    private companion object {
        // A film of twelve hours has 300 KB.
        const val MOST_PLAYLIST_BYTES = 2L * 1024 * 1024
        val ASK_AGAIN_AFTER = 1.seconds

        // Inside the minute a player waits for an answer.
        val BUSY_LIMIT = 50.seconds

        /** Null for a name no playback has. */
        fun typeOf(name: String): String? = when {
            name == QualityNames.INIT || QualityNames.isPart(name) -> "video/mp4"
            QualityNames.isSubtitle(name) -> "application/octet-stream"
            else -> null
        }
    }
}
