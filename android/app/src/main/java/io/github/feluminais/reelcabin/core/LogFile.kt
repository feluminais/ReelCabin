package io.github.feluminais.reelcabin.core

import java.io.File
import java.io.IOException
import java.time.Instant
import java.time.ZoneId
import java.time.format.DateTimeFormatter
import java.util.Locale
import java.util.concurrent.ExecutionException
import java.util.concurrent.ExecutorService
import java.util.concurrent.Executors
import java.util.concurrent.TimeUnit
import java.util.concurrent.TimeoutException

/**
 * The app's log lines on disk, in [folder], so a problem seen on the phone can be shared and read later. Lines are
 * written in order on a thread of their own. The file starts over in a second one once it passes [mostBytes], so the
 * two never take more than twice that.
 *
 * It holds what [Log] is given and nothing more, under the same rule: no token, fingerprint, invite or file path.
 */
public class LogFile(private val folder: File, private val mostBytes: Long = MOST_BYTES) {
    private val writer: ExecutorService = Executors.newSingleThreadExecutor { Thread(it, "ReelCabin log").apply { isDaemon = true } }
    private val current = File(folder, CURRENT)
    private val previous = File(folder, PREVIOUS)

    // Once the disk has refused, it is not asked again for every line.
    @Volatile
    private var failed = false

    public fun append(level: Log.Level, tag: String, message: String) {
        if (failed) return
        val line = "${STAMP.format(Instant.now())} ${level.name.first()} $tag: $message\n"
        writer.execute { write(line) }
    }

    /**
     * Both files as one, oldest line first, under [header], in a file of its own that a share can hand out. Waits for
     * lines still on their way. Null when it couldn't be written.
     */
    public fun export(header: String): File? {
        val done = writer.submit<File?> {
            try {
                val out = File(folder, EXPORT_FOLDER).apply { mkdirs() }.resolve(EXPORT)
                out.writeText(header + "\n\n")
                listOf(previous, current).filter(File::exists).forEach { out.appendBytes(it.readBytes()) }
                out
            } catch (_: IOException) {
                null
            }
        }
        return try {
            done.get(EXPORT_WAIT_S, TimeUnit.SECONDS)
        } catch (_: TimeoutException) {
            null
        } catch (_: ExecutionException) {
            null
        }
    }

    private fun write(line: String) {
        try {
            folder.mkdirs()
            if (current.length() > mostBytes) {
                previous.delete()
                current.renameTo(previous)
            }
            current.appendText(line)
        } catch (_: IOException) {
            failed = true
        }
    }

    public companion object {
        /** The folder an export goes to, for the file provider's paths. */
        public const val EXPORT_FOLDER: String = "export"

        private const val CURRENT = "reelcabin.log"
        private const val PREVIOUS = "reelcabin.1.log"
        private const val EXPORT = "reelcabin-log.txt"
        private const val MOST_BYTES = 512L * 1024
        private const val EXPORT_WAIT_S = 10L
        private val STAMP = DateTimeFormatter.ofPattern("yyyy-MM-dd HH:mm:ss.SSS", Locale.ROOT).withZone(ZoneId.systemDefault())
    }
}
