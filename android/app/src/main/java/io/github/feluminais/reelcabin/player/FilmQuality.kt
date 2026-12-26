package io.github.feluminais.reelcabin.player

import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.library.LibraryRepository
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ConnectionTest
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.net.QualityOffer
import io.github.feluminais.reelcabin.player.PlaybackTracks.Companion.sameLanguage
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.filterNotNull
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch
import kotlinx.serialization.Serializable

/**
 * What this phone's settings say about quality: whether the player shows any of it, and what films start at with the server
 * on the same network and away from it. Each is a [QualityPick] or the id of a choice.
 */
@Serializable
public data class QualitySettings(
    val shown: Boolean = true,
    val atHome: String = QualityPick.ORIGINAL,
    val away: String = QualityPick.AUTO,
)

/** What the player needs to offer a film's lower qualities, and what the settings say about them. */
public class QualityChoices(
    internal val connection: ConnectionTest,
    internal val streams: QualityUrls,
    internal val settings: suspend () -> QualitySettings,
)

/** What [FilmQuality] needs from the view model of the player. On the main thread. */
internal interface FilmPlace {
    /** Where the film is, or will start. */
    val positionS: Double

    /** The language the viewer wants to hear, or null for the file's choice. */
    val audioLanguage: String?

    /** Has the player open [source] where the film is by now, playing or paused as it is. */
    fun load(source: FilmSource)
}

/**
 * The quality of the film in the player: starts it in the one the settings ask for, moves the player from one to another
 * and brings back one the server forgot. On the main thread.
 *
 * @param url the film itself, as the proxy handed it out.
 */
internal class FilmQuality(
    offer: QualityOffer,
    private val url: String,
    private val fileId: Int,
    private val player: Player,
    private val place: FilmPlace,
    private val library: LibraryRepository,
    private val choices: QualityChoices,
    private val scope: CoroutineScope,
) : QualityFilm {
    private val ids = offer.choices.map { it.id }
    val quality = PlaybackQuality(offer, url, choices.streams, choices.connection, this, scope) { library.openQuality(fileId, it) }

    // What the player has, or had until the change under way.
    private var source: FilmSource? = null

    // The film stands still until another source is open.
    private var broken = false
    private val failure = MutableStateFlow<ApiErrorCode?>(null)

    /** Another source is being opened. What the player makes of the one before it, and why this one fails, stays here. */
    var isMoving = false
        private set

    // Asked for only when the film starts at a lower quality. Otherwise the player has said it by then.
    private val inFile = scope.async(start = CoroutineStart.LAZY) { audioIn((library.mediaInfo(fileId) as? Outcome.Ok)?.value) }
    private val ownAudio = MutableStateFlow<List<Track>>(emptyList())

    /**
     * What the quality sheet shows, and beside it the film's own audio tracks while what plays holds only the one that is
     * on. Otherwise null.
     */
    val shown: Flow<Pair<QualityMenu, List<Track>?>> = combine(quality.menu, ownAudio) { menu, tracks ->
        val on = quality.audio?.plus(1) ?: (tracks.firstOrNull(Track::selected) ?: tracks.firstOrNull())?.id
        menu to tracks.takeUnless { quality.isOriginal || it.isEmpty() }?.map { it.copy(selected = it.id == on) }
    }

    override val positionS: Double get() = place.positionS

    /** Opens the film at the quality [settings] ask for, or as it is when that one can't be had. */
    suspend fun start(settings: QualitySettings) {
        val pick = if (settings.atHome == settings.away || choices.connection.isNearby()) settings.atHome else settings.away
        quality.pick(if (pick == QualityPick.AUTO || pick in ids) pick else QualityPick.ORIGINAL).join()
        // The viewer may have picked another one meanwhile.
        quality.menu.first { !it.changing }
        if (quality.isOriginal) {
            if (source == null) source = FilmSource(url).also(place::load)
        } else {
            scope.launch { ownAudio.value = inFile.await() }
        }
    }

    /** @return true when [code] is why the change under way fails, which then says so itself. */
    fun onFailed(code: ApiErrorCode): Boolean {
        if (isMoving) failure.value = code
        return isMoving
    }

    /** Whether [code] says that the server has the film, and only this playback of it no longer. */
    fun isForgotten(code: ApiErrorCode): Boolean =
        !quality.isOriginal && (code == ApiErrorCode.NotFound || code == ApiErrorCode.QualityBusy)

    /** @return why the film can't go on, or null once it does, at the same quality or as itself. */
    suspend fun openAgain(): QualityProblem? {
        broken = true
        var problem: QualityProblem?
        do {
            quality.openAgain().join()
            // The viewer may have picked another one meanwhile, or the same one.
            problem = quality.menu.first { !it.changing }.problem
        } while (broken && problem == null && !quality.isOriginal)
        return if (broken) problem ?: QualityProblem.Failed else null
    }

    override suspend fun audioTrack(): Int? = (if (source == null) preferred() else audioOn())?.minus(1)

    override suspend fun goOnWith(source: FilmSource, orBack: Boolean): QualityProblem? {
        val before = this.source?.let { if (it.url == url) it.copy(audio = audioOn() ?: it.audio) else it }
        if (before?.url == url) {
            player.state.value.tracks.filter { it.kind == TrackKind.Audio }.ifEmpty { null }?.let { ownAudio.value = it }
        }
        failure.value = null
        isMoving = true
        var isOpen = false
        try {
            place.load(source)
            isOpen = combine(player.state, failure) { now, code ->
                if (now.open == source.url) true else false.takeIf { now.failed || code != null }
            }.filterNotNull().first()
            return if (isOpen) null else PlaybackQuality.problemOf(failure.value ?: ApiErrorCode.Unknown)
        } finally {
            if (isOpen || !orBack) this.source = source else before?.let(place::load)
            if (isOpen) broken = false
            isMoving = false
        }
    }

    private fun audioOn(): Int? = player.state.value.tracks.firstOrNull { it.kind == TrackKind.Audio && it.selected }?.id

    private suspend fun preferred(): Int? {
        val wanted = place.audioLanguage ?: return null
        return inFile.await().firstOrNull { sameLanguage(it.language, wanted) }?.id
    }
}

/** The audio inside a file, under the numbers the player gives it. */
internal fun audioIn(info: MediaInfoReply?): List<Track> = info?.audioTracks.orEmpty().filterNot { it.isExternal }
    .mapIndexed { index, audio ->
        Track(index + 1, TrackKind.Audio, audio.language, audio.title, audio.codec, audio.isDefault)
    }
