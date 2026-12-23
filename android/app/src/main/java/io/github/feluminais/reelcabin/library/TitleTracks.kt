package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.connect.writeAtomically
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.player.ProgressOutbox
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlinx.serialization.json.Json
import java.io.File
import java.io.IOException

/**
 * The audio and subtitles picked for single titles, as a file on this phone. A title has an entry only while something
 * is picked for it, and a null in it follows Settings. One account on one server has one file, which outlives a sign-out.
 */
public class TitleTracks(private var file: File, private val io: CoroutineDispatcher = Dispatchers.IO) {
    private val gate = Mutex()
    private var read = false
    private val _all = MutableStateFlow<Map<Int, PlaybackTracks>>(emptyMap())

    /** By title id. Empty until [load] has run. */
    public val all: StateFlow<Map<Int, PlaybackTracks>> = _all.asStateFlow()

    public suspend fun load(): Map<Int, PlaybackTracks> = gate.withLock { current() }

    /** What to play the title with: what was picked for it, and [defaults] for the rest. */
    public suspend fun over(titleId: Int, defaults: PlaybackTracks): PlaybackTracks {
        val picked = load()[titleId] ?: return defaults
        return PlaybackTracks(picked.audioLanguage ?: defaults.audioLanguage, picked.subtitles ?: defaults.subtitles)
    }

    public suspend fun set(titleId: Int, tracks: PlaybackTracks): Outcome<Unit> = gate.withLock {
        val next = if (tracks == PlaybackTracks()) current() - titleId else current() + (titleId to tracks)
        ioCall {
            withContext(io) { file.writeAtomically(Json.encodeToString(next).encodeToByteArray()) }
            _all.value = next
        }
    }

    /** The account was renamed. */
    public suspend fun moveTo(newFile: File): Unit = gate.withLock {
        if (file.absoluteFile == newFile.absoluteFile) return
        current()
        val old = file
        file = newFile
        withContext(io) { if (old.exists() && !old.renameTo(newFile)) Log.w(TAG, "The titles' tracks couldn't be moved.") }
    }

    private suspend fun current(): Map<Int, PlaybackTracks> {
        if (!read) {
            _all.value = withContext(io) { readFile() }
            read = true
        }
        return _all.value
    }

    private fun readFile(): Map<Int, PlaybackTracks> {
        if (!file.exists()) return emptyMap()
        return try {
            JSON.decodeFromString(file.readText())
        } catch (e: IOException) {
            unreadable(e)
        } catch (e: IllegalArgumentException) {
            unreadable(e)
        }
    }

    private fun unreadable(e: Exception): Map<Int, PlaybackTracks> {
        Log.w(TAG, "The titles' tracks can't be read: ${e.javaClass.simpleName}")
        return emptyMap()
    }

    public companion object {
        /** One file per account and server, in [folder]. */
        public fun fileIn(folder: File, fingerprint: String, accountName: String): File =
            File(folder, ProgressOutbox.fileIn(folder, fingerprint, accountName).name.replace("pending-progress", "title-tracks"))

        private const val TAG = "TitleTracks"
        private val JSON = Json { ignoreUnknownKeys = true }
    }
}
