package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ConnectionSpeed
import io.github.feluminais.reelcabin.net.ConnectionTest
import io.github.feluminais.reelcabin.net.OpenQualityReply
import io.github.feluminais.reelcabin.net.OpenQualityRequest
import io.github.feluminais.reelcabin.net.QualityNames
import io.github.feluminais.reelcabin.net.QualityOffer
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.NonCancellable
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** What a viewer picks beside the id of one of the lower qualities. */
public object QualityPick {
    /** What the connection carries: the file itself on the same network, or what a measured speed allows. */
    public const val AUTO: String = "auto"

    /** The file itself. */
    public const val ORIGINAL: String = "original"

    /** What Settings offers to start films at. A film that lacks one starts as the file itself. */
    public val DEFAULTS: List<String> = listOf(AUTO, ORIGINAL, "1080p", "720p", "480p")
}

/** Why another quality or a speed test didn't come about. The film plays on. */
public enum class QualityProblem { Busy, TestedTooOften, Unreachable, Failed }

/**
 * A film's quality, as its sheet shows it.
 *
 * @param picked what the viewer picked: a [QualityPick] or a choice's id.
 * @param playing what plays: [QualityPick.ORIGINAL] or a choice's id.
 * @param recommended the best the connection carries, in the same words. Null while its speed isn't known.
 * @param speed the last measurement, or null when there is none or it is old.
 * @param changing another quality is being opened. The old one plays until then.
 * @param canTest false once the server has said that it has no speed test.
 */
public data class QualityMenu(
    val offer: QualityOffer,
    val picked: String = QualityPick.ORIGINAL,
    val playing: String = QualityPick.ORIGINAL,
    val recommended: String? = null,
    val speed: ConnectionSpeed? = null,
    val changing: Boolean = false,
    val testing: Boolean = false,
    val canTest: Boolean = true,
    val problem: QualityProblem? = null,
) {
    /** The height of the picture that arrives now. */
    val height: Int get() = offer.choices.firstOrNull { it.id == playing }?.height ?: offer.sourceHeight
}

/** What the quality sheet asks. */
public interface QualityActions {
    /** The sheet opened or closed. Closing it ends a speed test. */
    public fun onQualityShown(shown: Boolean) {}

    /** A [QualityPick] or the id of a choice. */
    public fun onQualityPicked(pick: String) {}

    public fun onSpeedTest() {}

    public fun onSpeedTestCancelled() {}
}

/** What a change of quality needs from the film that plays. On the main thread. */
internal interface QualityFilm {
    /** Where the film is. Before anything is open, where it will start. */
    val positionS: Double

    /**
     * The audio that is on, counted from 0 among the file's own, or null for the file's choice. Asked while the file
     * itself is open, or nothing is yet.
     */
    suspend fun audioTrack(): Int?

    /**
     * Goes on with another source of the same film where this one is by then, or starts with it. Suspends until it is open.
     * When it can't be opened, or the caller is cancelled, the film goes back to the source before if [orBack].
     *
     * @return why it can't be opened, or null once it is.
     */
    suspend fun goOnWith(source: FilmSource, orBack: Boolean): QualityProblem?
}

/**
 * The quality of one film in the built-in player. A change keeps the old source until the new one is open, so a refusal is
 * only that, and a later pick overtakes one that is still under way. On the main thread.
 *
 * Keep in step with PlaybackQuality.cs: what is recommended, and when a playback on the server is opened and closed.
 *
 * @param url the film itself, from [streams].
 * @param open asks the server for a playback at a lower quality.
 */
internal class PlaybackQuality(
    private val offer: QualityOffer,
    private val url: String,
    private val streams: QualityUrls,
    private val connection: ConnectionTest,
    private val film: QualityFilm,
    private val scope: CoroutineScope,
    private val open: suspend (OpenQualityRequest) -> Outcome<OpenQualityReply>,
) {
    private val _menu = MutableStateFlow(QualityMenu(offer))
    val menu: StateFlow<QualityMenu> = _menu.asStateFlow()

    private val turn = Mutex()

    // The latest change, which cancels the one before it.
    private var change: Job? = null
    private var test: Job? = null

    // Changed only by whoever has the turn.
    private var picked = QualityPick.ORIGINAL
    private var folder: String? = null

    /** The audio that was on when the film left its own file, counted from 0 among the file's, or null for the file's choice. */
    var audio: Int? = null
        private set

    val isOriginal: Boolean get() = folder == null

    /** Ends once [pick] plays, or the film goes on as it was. */
    fun pick(pick: String): Job = change(pick) {
        val target = if (pick == QualityPick.AUTO) forConnection() else Outcome.Ok(pick)
        val problem = when (target) {
            is Outcome.Err -> problemOf(target.error)
            is Outcome.Ok -> if (target.value == _menu.value.playing) null else switch(target.value, audioNow())
        }
        if (problem == null) picked = pick
        if (pick == QualityPick.AUTO) known()
        problem
    }

    /** At a lower quality the stream holds one audio track, so another one is another playback. */
    fun pickAudio(track: Int): Job = change(null) {
        if (isOriginal || track == audio) null else switch(_menu.value.playing, track)
    }

    /**
     * The server no longer knows the playback, as after a restart: the same quality again in a new one, and the film
     * itself when the server gives none. One that is out of reach is asked again later.
     */
    fun openAgain(): Job = change(null) {
        if (isOriginal) return@change null
        val problem = switch(_menu.value.playing, audio, orBack = false)
        if (problem != null && problem != QualityProblem.Unreachable) {
            picked = QualityPick.ORIGINAL
            switch(QualityPick.ORIGINAL, audio, orBack = false)
        }
        problem
    }

    /** What the connection is known to carry, for a sheet that opens. */
    fun refresh() {
        scope.launch { known() }
    }

    fun startTest() {
        if (test?.isActive == true) return
        _menu.update { it.copy(testing = true, problem = null) }
        test = scope.launch {
            try {
                val outcome = apiCall { connection.measure() }
                known()
                _menu.update {
                    when (outcome) {
                        is Outcome.Ok -> it.copy(canTest = outcome.value != null)
                        is Outcome.Err -> it.copy(problem = problemOfTest(outcome.error))
                    }
                }
            } finally {
                _menu.update { it.copy(testing = false) }
            }
        }
    }

    fun endTest() {
        test?.cancel()
    }

    /** The sheet closed: what it said isn't news the next time. */
    fun forgetProblem() {
        _menu.update { it.copy(problem = null) }
    }

    private suspend fun audioNow(): Int? = if (isOriginal) film.audioTrack() else audio

    private suspend fun known() {
        val speed = connection.latest()
        val best = if (speed != null) bestFor(offer, speed.bitsPerSecond) else QualityPick.ORIGINAL.takeIf { connection.isNearby() }
        _menu.update { it.copy(speed = speed, recommended = best) }
    }

    private suspend fun forConnection(): Outcome<String> {
        if (connection.isNearby()) return Outcome.Ok(QualityPick.ORIGINAL)
        val outcome = connection.latest()?.let { Outcome.Ok(it) } ?: apiCall { connection.measure() }
        return when (outcome) {
            is Outcome.Err -> outcome
            is Outcome.Ok -> Outcome.Ok(outcome.value?.let { bestFor(offer, it.bitsPerSecond) } ?: _menu.value.playing)
        }
    }

    private fun change(pick: String?, work: suspend () -> QualityProblem?): Job {
        change?.cancel()
        _menu.update { it.copy(picked = pick ?: it.picked, changing = true, problem = null) }
        return scope.launch {
            // One that is overtaken ends here, and leaves the menu to the later one.
            val problem = turn.withLock { work() }
            _menu.update { it.copy(picked = picked, changing = false, problem = problem) }
        }.also { change = it }
    }

    private class Next(val folder: String?, val source: FilmSource)

    private suspend fun switch(target: String, audio: Int?, orBack: Boolean = true): QualityProblem? {
        val next = if (target == QualityPick.ORIGINAL) {
            Next(null, FilmSource(url, audio?.plus(1)))
        } else {
            // Not stopped half-way: the server would have a playback nobody knows the name of.
            when (val reply = withContext(NonCancellable) { open(OpenQualityRequest(target, film.positionS, audio)) }) {
                is Outcome.Err -> return problemOf(reply.error)
                is Outcome.Ok -> nextOf(reply.value) ?: return QualityProblem.Failed
            }
        }
        var taken = false
        try {
            currentCoroutineContext().ensureActive()
            val problem = film.goOnWith(next.source, orBack)
            // With no way back the film keeps the new source, open or not.
            taken = problem == null || !orBack
            if (taken) take(target, audio, next.folder)
            return problem
        } finally {
            // Waited for: until the server has closed it, the one before it can't go on.
            if (!taken) next.folder?.let { withContext(NonCancellable) { streams.releaseQuality(it).join() } }
        }
    }

    private fun take(target: String, audio: Int?, folder: String?) {
        val before = this.folder
        this.folder = folder
        this.audio = audio
        _menu.update { it.copy(playing = target) }
        before?.let(streams::releaseQuality)
    }

    private fun nextOf(reply: OpenQualityReply): Next? {
        // A subtitle left out would give the others the wrong numbers.
        if (!reply.subtitles.all { QualityNames.isSubtitle(it.name) }) return null
        val folder = streams.qualityUrlFor(url, reply.session) ?: return null
        val inside = reply.subtitles.map { InsideSubtitle(folder + it.name, it.language, it.title, it.default) }
        return Next(folder, FilmSource(folder + QualityNames.PLAYLIST, inside = inside))
    }

    companion object {
        // A third to spare: a film's rate and a connection's speed both go up and down.
        private const val HEADROOM = 1.35

        /** The best that goes through a connection, or the smallest there is. */
        fun bestFor(offer: QualityOffer, bitsPerSecond: Long): String {
            if (offer.sourceBitsPerSecond * HEADROOM <= bitsPerSecond || offer.choices.isEmpty()) return QualityPick.ORIGINAL
            return (offer.choices.firstOrNull { it.bitsPerSecond * HEADROOM <= bitsPerSecond } ?: offer.choices.last()).id
        }

        private fun problemOfTest(error: AppError): QualityProblem =
            if ((error as? AppError.Api)?.code == ApiErrorCode.Busy) QualityProblem.TestedTooOften else problemOf(error)

        private fun problemOf(error: AppError): QualityProblem = when (error) {
            is AppError.Api -> problemOf(error.code)
            is AppError.Unreachable -> QualityProblem.Unreachable
            else -> QualityProblem.Failed
        }

        fun problemOf(code: ApiErrorCode): QualityProblem = when (code) {
            ApiErrorCode.QualityBusy -> QualityProblem.Busy
            ApiErrorCode.Unreachable -> QualityProblem.Unreachable
            else -> QualityProblem.Failed
        }
    }
}
