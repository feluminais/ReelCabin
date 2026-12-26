package io.github.feluminais.reelcabin.player

import okhttp3.Response
import java.io.IOException
import java.io.InputStream
import java.io.OutputStream
import java.util.Locale

/** The HTTP that [StreamProxy] speaks with a player: one request on each connection. */
internal object ProxyHttp {
    class Head(val method: String, val path: String, val headers: Map<String, String>)

    const val OK = 200
    const val PARTIAL = 206
    const val NOT_FOUND = 404
    const val METHOD_NOT_ALLOWED = 405
    const val BAD_GATEWAY = 502
    const val BUFFER_BYTES = 64 * 1024
    val NO_SNIFFING = "X-Content-Type-Options" to "nosniff"
    private const val MOST_HEAD_BYTES = 16 * 1024
    private const val REQUEST_LINE_PARTS = 3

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

    private fun reasonOf(status: Int): String = when (status) {
        OK -> "OK"
        PARTIAL -> "Partial Content"
        NOT_FOUND -> "Not Found"
        METHOD_NOT_ALLOWED -> "Method Not Allowed"
        BAD_GATEWAY -> "Bad Gateway"
        else -> "Status"
    }

    /**
     * Copies a body until it ends or the server cuts it, but for its first [skip] bytes. A write that fails is the player
     * leaving, and is thrown.
     *
     * @return the bytes copied, and whether the server cut the body.
     */
    fun copy(response: Response, out: OutputStream, buffer: ByteArray, skip: Long = 0): Pair<Long, Boolean> {
        val body = response.body?.byteStream() ?: return 0L to false
        var left = skip
        var copied = 0L
        while (true) {
            val read = try {
                body.read(buffer)
            } catch (_: IOException) {
                return copied to true
            }
            if (read < 0) return copied to (left > 0)
            val known = minOf(left, read.toLong()).toInt()
            left -= known
            out.write(buffer, known, read - known)
            copied += read - known
        }
    }
}
