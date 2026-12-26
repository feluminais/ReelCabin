package io.github.feluminais.reelcabin.player

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.downloads.LocalDownloads
import io.github.feluminais.reelcabin.downloads.LocalVideo
import io.github.feluminais.reelcabin.library.LibraryRepository
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ExtraKind
import io.github.feluminais.reelcabin.net.ExtraReply
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.party.PartySeat
import io.github.feluminais.reelcabin.party.PartyStart
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File
import java.time.DateTimeException
import java.time.Instant
import java.util.Locale
import kotlin.math.abs
import kotlin.math.roundToInt
import kotlin.time.Duration.Companion.seconds

/** Why the player closed, for the screen to say. */
public enum class PlayerProblem { Stopped, Gone, DriveOff, TooMany, Unreachable, NotShared, SignedOut, CantPlay, NoPlayer }

/** One playable episode of the open show, for switching inside the player. */
public data class EpisodeChoice(val fileId: Int, val label: String, val name: String, val watched: Boolean)

/**
 * [episode] is the episode's label, such as "S01E02", or null for a film. [ended]: the file played out. [nextFileId]:
 * the episode to offer next. [problem]: the player closed, and why. [canSteer]: false while a watch-together room lets
 * others play, pause and seek, and not this phone. [quality] is null where the film has only one. [ownAudio]: the film's
 * audio tracks while what plays holds only the one that is on.
 */
public data class PlayerScreenState(
    val title: String = "",
    val episode: String? = null,
    val loading: Boolean = true,
    val problem: PlayerProblem? = null,
    val ended: Boolean = false,
    val nextFileId: Int? = null,
    val speed: Double = 1.0,
    val holdingSpeed: Double? = null,
    val fit: VideoFit = VideoFit.Fit,
    val inRoom: Boolean = false,
    val canSteer: Boolean = true,
    val currentFileId: Int = 0,
    val episodes: List<EpisodeChoice> = emptyList(),
    val audioDelayS: Double = 0.0,
    val subtitleDelayS: Double = 0.0,
    val subtitleScale: Double = 1.0,
    val subtitlePos: Int = DEFAULT_SUBTITLE_POS,
    val volumeBoost: Int = NORMAL_VOLUME,
    val quality: QualityMenu? = null,
    val ownAudio: List<Track>? = null,
    val creditsStartS: Double? = null,
)

/**
 * Plays one file, from the phone when it was downloaded and through the stream proxy when not, and keeps its progress: it
 * resumes where the viewer stopped unless the file was watched, saves the place every 10 s of playing, on a pause, when the
 * screen is left and at the end, and marks the file watched at 90%. A stream that fails closes the player with its reason
 * and never counts as the end. One that only lost the connection, as while the phone slept, opens again where it was once
 * the server answers.
 *
 * A downloaded file plays with no connection. Its place then goes to the outbox, which sends it when the server is back.
 *
 * In a watch-together session on this file the player takes its seat in [party]: it opens where the room is, the room
 * offers the next episode, and it plays on out of sight until the session lets it go.
 *
 * With [quality], a film the server has at lower qualities starts in the one the settings ask for and can change it.
 *
 * @param output where the screen hands the picture, when the player draws one.
 */
public class PlayerViewModel(
    private val library: LibraryRepository,
    private val streams: StreamUrls,
    private val outbox: ProgressOutbox,
    private val player: Player,
    private val titleId: Int,
    private val fileId: Int,
    private val downloads: LocalDownloads,
    public val output: VideoOutput? = null,
    private val io: CoroutineDispatcher = Dispatchers.IO,
    private val party: PartySeat? = null,
    private val trackDefaults: suspend () -> PlaybackTracks = { PlaybackTracks() },
    private val quality: QualityChoices? = null,
) : ViewModel(), PlaybackActions, PlaybackTuningActions, QualityActions, ConnectionReader by player {
    private val _state = MutableStateFlow(PlayerScreenState(currentFileId = fileId))
    public val state: StateFlow<PlayerScreenState> = _state.asStateFlow()

    /** What the player is doing, as it plays. */
    public val playback: StateFlow<PlayerState> = player.state

    private val urls = mutableListOf<String>()
    private var video: String? = null
    private var tracks = PlaybackTracks()
    private var subtitles = emptyList<String>()

    // Null where the film has no other quality. The player has the film open once started.
    private var film: FilmQuality? = null
    private var started = false
    private val place = object : FilmPlace {
        override val positionS: Double get() = placeNow(party?.startFor(player))
        override val audioLanguage: String? get() = tracks.audioLanguage

        override fun load(source: FilmSource) = this@PlayerViewModel.load(source)
    }
    private var durationS = 0.0
    private var creditsStartS: Double? = null
    private var positionS: Double? = null
    private var savedAtS = 0.0
    private var marked = false

    // Once either holds, what the player says changes nothing. A failure still closes a player that ended early: a
    // stream that broke may reach the player as its end before its reason reaches this.
    private var ended = false
    private var closed = false

    // False while the screen is out of sight.
    private val inSight = MutableStateFlow(true)

    // Set while a stream that lost its connection waits to open again, with how often in a row it did.
    private var reconnecting: Job? = null
    private var reconnects = 0

    // Whether a film that isn't open yet, or not again, then plays or stays paused.
    private var playAgain = true

    private val followed: Boolean get() = party?.followed?.value === player

    init {
        library.playerOpened()
        party?.attach(fileId, player)
        viewModelScope.launch { streams.failures.collect { (url, code) -> if (url == video) onStreamFailed(code) } }
        viewModelScope.launch { start() }
        party?.let { seat ->
            viewModelScope.launch { followParty(seat) }
            viewModelScope.launch {
                combine(seat.followed, seat.canSteer) { now, canSteer -> now !== player || canSteer }
                    .collect { canSteer -> _state.update { it.copy(canSteer = canSteer) } }
            }
            // An end the room reaches later, as after a person's skip, is this player's end from then on.
            viewModelScope.launch { seat.endedWithRoom.collect { if (it === player) onPlayback(player.state.value) } }
        }
    }

    // In a session the room hears of it at the same moment, and may say no.
    override fun onPlayPause() {
        playAgain = !player.state.value.playing
        when {
            followed -> party?.press(if (playAgain) PartyCommandKind.Play else PartyCommandKind.Pause)
            playAgain -> player.play()
            else -> player.pause()
        }
    }

    override fun onSeek(positionS: Double) {
        val at = positionS.coerceIn(0.0, durationS.coerceAtLeast(0.0))
        if (followed) party?.press(PartyCommandKind.Seek, at) else player.seek(at)
    }

    override fun onSkip(deltaS: Double) {
        onSeek(player.state.value.positionS + deltaS)
    }

    override fun onAudioPicked(id: Int) {
        val lower = film?.quality?.takeUnless { it.isOriginal }
        if (lower != null) lower.pickAudio(id - 1) else player.selectAudio(id)
    }

    override fun onSubtitlePicked(id: Int?) {
        player.selectSubtitle(id)
    }

    override fun onSpeedPicked(speed: Double) {
        if (followed) return
        player.setSpeed(speed)
        _state.update { it.copy(speed = speed) }
    }

    override fun onFitPicked(fit: VideoFit) {
        player.setFit(fit)
        _state.update { it.copy(fit = fit) }
    }

    override fun onAudioDelayChange(seconds: Double) {
        val rounded = (seconds * DELAY_STEPS_PER_S).roundToInt() / DELAY_STEPS_PER_S
        player.setAudioDelay(rounded)
        _state.update { it.copy(audioDelayS = rounded) }
    }

    override fun onSubtitleDelayChange(seconds: Double) {
        val rounded = (seconds * DELAY_STEPS_PER_S).roundToInt() / DELAY_STEPS_PER_S
        player.setSubtitleDelay(rounded)
        _state.update { it.copy(subtitleDelayS = rounded) }
    }

    override fun onSubtitleScaleChange(scale: Double) {
        val clamped = ((scale * SCALE_STEPS).roundToInt() / SCALE_STEPS).coerceIn(MIN_SUBTITLE_SCALE, MAX_SUBTITLE_SCALE)
        player.setSubtitleScale(clamped)
        _state.update { it.copy(subtitleScale = clamped) }
    }

    override fun onSubtitlePosChange(pos: Int) {
        val clamped = pos.coerceIn(0, DEFAULT_SUBTITLE_POS)
        player.setSubtitlePos(clamped)
        _state.update { it.copy(subtitlePos = clamped) }
    }

    override fun onVolumeBoostChange(percent: Int) {
        val clamped = percent.coerceIn(NORMAL_VOLUME, MAX_VOLUME)
        player.setVolumeBoost(clamped)
        _state.update { it.copy(volumeBoost = clamped) }
    }

    override fun onHoldSpeed(active: Boolean, holdSpeed: Double) {
        if (followed) return
        if (active) {
            player.setSpeed(holdSpeed)
            _state.update { it.copy(holdingSpeed = holdSpeed) }
        } else {
            val base = _state.value.speed
            player.setSpeed(base)
            _state.update { it.copy(holdingSpeed = null) }
        }
    }

    override fun onQualityShown(shown: Boolean) {
        val quality = film?.quality ?: return
        if (shown) {
            quality.refresh()
        } else {
            quality.endTest()
            quality.forgetProblem()
        }
    }

    override fun onQualityPicked(pick: String) {
        if (!closed) film?.quality?.pick(pick)
    }

    override fun onSpeedTest() {
        film?.quality?.startTest()
    }

    override fun onSpeedTestCancelled() {
        film?.quality?.endTest()
    }

    /**
     * The screen went out of sight, as when the phone is locked: playback waits for the viewer. In a session it plays on
     * with the room, and waits once the session lets it go.
     */
    public fun onLeft() {
        inSight.value = false
        onSetAside()
    }

    /** The viewer is busy with something in front of the film, as when picking another player: it waits, as in [onLeft]. */
    public fun onSetAside() {
        if (ended || closed) return
        if (!followed) {
            playAgain = false
            player.pause()
        }
        save()
    }

    /** The screen is in sight again. */
    public fun onShown() {
        inSight.value = true
    }

    override fun onCleared() {
        if (!ended && !closed) save()
        party?.detach(player)
        player.close()
        urls.forEach(streams::release)
        library.playerClosed()
    }

    // A session that lets the player go while it is out of sight leaves it waiting for the viewer.
    private suspend fun followParty(seat: PartySeat) {
        var wasFollowed = false
        seat.followed.collect { now ->
            val isFollowed = now === player
            if (wasFollowed && !isFollowed && !inSight.value) onLeft()
            // The room plays at one speed.
            if (isFollowed && (_state.value.speed != 1.0 || _state.value.holdingSpeed != null)) player.setSpeed(1.0)
            _state.update {
                it.copy(
                    inRoom = isFollowed,
                    speed = if (isFollowed) 1.0 else it.speed,
                    holdingSpeed = if (isFollowed) null else it.holdingSpeed,
                )
            }
            wasFollowed = isFollowed
        }
    }

    private suspend fun start() {
        val local = (ioCall { withContext(io) { downloads.local(fileId) } } as? Outcome.Ok)?.value
        if (local != null) return startLocal(local)
        // Android can bring this page back before the phone's network is.
        val file = when (val outcome = fileOnceReachable(START_TRIES)) {
            is Outcome.Err -> return close(problemOf(outcome.error))
            is Outcome.Ok -> outcome.value ?: return close(PlayerProblem.NotShared)
        }
        // Without them the file still plays, with the subtitles inside it.
        val extras = (library.extras(fileId) as? Outcome.Ok)?.value.orEmpty()
        subtitles = when (val handed = ioCall { withContext(io) { handOut(file, extras) } }) {
            is Outcome.Err -> return close(PlayerProblem.NoPlayer)
            is Outcome.Ok -> handed.value
        }

        play(file, checkNotNull(video))
    }

    // The server's saved place is asked for only while it can answer. With no connection, the outbox's place, or else the
    // one saved with the download.
    private suspend fun startLocal(local: LocalVideo) {
        val file = if (library.connected) (library.file(fileId) as? Outcome.Ok)?.value else null
        video = local.file.path
        val startS = if (file != null) resumeAt(file, outbox.waiting(fileId)) else resumeAt(local, outbox.waiting(fileId))
        subtitles = local.subtitles.map(File::getPath)
        // Found by the server since, for the same file.
        creditsStartS = local.creditsStartS ?: file?.takeIf { it.version == local.version }?.creditsStartS
        play(local.title, local.episodeLabel, file?.durationS ?: local.durationS, startS) { load(FilmSource(local.file.path)) }
    }

    private suspend fun play(file: FileReply, url: String) {
        val choices = quality
        val settings = choices?.settings?.invoke()?.takeIf { it.shown }
        val offer = file.quality
        val film = if (choices != null && settings != null && offer != null) {
            FilmQuality(offer, url, fileId, player, place, library, choices, viewModelScope)
        } else {
            null
        }
        this.film = film
        creditsStartS = file.creditsStartS
        play(file.title, file.episodeLabel, file.durationS ?: 0.0, resumeAt(file, outbox.waiting(fileId))) {
            if (film == null || settings == null) load(FilmSource(url)) else startAt(film, settings)
        }
    }

    // In a session the room says where, and whether to wait for Start.
    private suspend fun play(title: String, episode: String?, durationS: Double, startS: Double, open: suspend () -> Unit) {
        tracks = trackDefaults()
        if (closed) return

        this.durationS = durationS
        savedAtS = party?.startFor(player)?.startS ?: startS
        // A new file starts clean. The viewer's speed, fit, subtitle scale, boost and room carry over.
        _state.update {
            PlayerScreenState(
                title = title,
                episode = episode,
                loading = film != null,
                speed = it.speed,
                fit = it.fit,
                inRoom = it.inRoom,
                canSteer = it.canSteer,
                currentFileId = fileId,
                episodes = it.episodes,
                nextFileId = it.nextFileId,
                subtitleScale = it.subtitleScale,
                subtitlePos = it.subtitlePos,
                volumeBoost = it.volumeBoost,
                creditsStartS = creditsStartS,
            )
        }
        viewModelScope.launch { player.state.collect(::onPlayback) }
        viewModelScope.launch { loadEpisodes() }
        open()
        started = true
    }

    private suspend fun startAt(film: FilmQuality, settings: QualitySettings) {
        viewModelScope.launch { film.shown.collect { (menu, audio) -> _state.update { it.copy(quality = menu, ownAudio = audio) } } }
        film.start(settings)
        _state.update { it.copy(loading = reconnecting != null) }
        // What the player said while the start was under way didn't count.
        onPlayback(player.state.value)
    }

    private fun placeNow(room: PartyStart?): Double = room?.startS ?: positionS ?: savedAtS

    private fun load(source: FilmSource) {
        if (closed) return
        val room = party?.startFor(player)
        val paused = room?.paused ?: !(if (started && reconnecting == null) player.state.value.playing else playAgain)
        if (started) player.change(source, placeNow(room), paused) else player.open(source, placeNow(room), paused, subtitles, tracks)
    }

    private suspend fun loadEpisodes() {
        val details = if (library.connected) {
            (library.title(titleId) as? Outcome.Ok)?.value
        } else {
            library.cachedTitle(titleId)
        } ?: return
        val all = episodesOf(details)
        val choices = if (library.connected) {
            all
        } else {
            withContext(io) { all.filter { it.fileId == fileId || downloads.local(it.fileId) != null } }
        }
        if (choices.isEmpty()) return
        val index = choices.indexOfFirst { it.fileId == fileId }
        val next = if (index >= 0 && index + 1 < choices.size) choices[index + 1].fileId else null
        _state.update { it.copy(episodes = choices, nextFileId = it.nextFileId ?: next) }
    }

    private fun onStreamFailed(code: ApiErrorCode) {
        val film = film
        val isForgotten = film?.isForgotten(code) == true
        when {
            closed || marked && ended -> Unit
            // The film goes on as it was.
            film?.onFailed(code) == true -> Unit
            code != ApiErrorCode.Unreachable && !isForgotten -> close(problemOf(code))
            // One loss fails every request the player had open.
            reconnecting != null -> Unit
            reconnects >= MOST_RECONNECTS -> close(problemOf(code))
            film != null && isForgotten -> goOn { openAgain(film) }
            else -> goOn(::reconnect)
        }
    }

    /** Has a film whose stream broke go on by [again], once there is someone to watch it. */
    private fun goOn(again: suspend () -> Unit) {
        reconnects++
        // The player may have taken the broken stream for the end of the file already, and stopped there.
        playAgain = ended || player.state.value.playing
        ended = false
        save()
        _state.update { it.copy(loading = true, ended = false) }
        reconnecting = viewModelScope.launch {
            // Out of sight the phone may have no network, and nobody is waiting. The room waits for a player it drives.
            if (!followed) inSight.first { it }
            again()
        }
    }

    private suspend fun reconnect() {
        when (val outcome = fileOnceReachable(RECONNECT_TRIES)) {
            is Outcome.Err -> close(problemOf(outcome.error))
            is Outcome.Ok -> if (outcome.value == null) close(PlayerProblem.NotShared) else reopen()
        }
    }

    private fun reopen() {
        // First: the stream may break again as soon as it is opened.
        reconnecting = null
        val room = party?.startFor(player)
        _state.update { it.copy(loading = false) }
        player.reopen(placeNow(room), paused = room?.paused ?: !playAgain)
    }

    private suspend fun openAgain(film: FilmQuality) {
        val problem = film.openAgain()
        reconnecting = null
        when (problem) {
            null -> _state.update { it.copy(loading = false) }
            QualityProblem.Unreachable -> onStreamFailed(ApiErrorCode.Unreachable)
            else -> close(PlayerProblem.CantPlay)
        }
    }

    /** The file from the server, asked for up to [tries] times while it is out of reach. */
    private suspend fun fileOnceReachable(tries: Int): Outcome<FileReply?> {
        repeat(tries - 1) {
            val outcome = library.file(fileId)
            if ((outcome as? Outcome.Err)?.error !is AppError.Unreachable) return outcome
            delay(RETRY_EVERY)
        }
        return library.file(fileId)
    }

    /** The video's URL, kept in [video], and those of its subtitle files. */
    private fun handOut(file: FileReply, extras: List<ExtraReply>): List<String> {
        video = streams.urlFor(fileId, file.fileName).also(urls::add)
        return extras.filter { it.kind == ExtraKind.Subtitle }.map { streams.extraUrlFor(fileId, it.n, it.name).also(urls::add) }
    }

    private fun onPlayback(now: PlayerState) {
        // The room can send an ended player back into the file: it plays and keeps its place again from there.
        if (ended && !now.ended && followed && !closed) {
            ended = false
            _state.update { it.copy(ended = false, nextFileId = null) }
        }
        if (ended || closed || isFalseEnd(now)) return
        // What the player makes of the stream it lost, or of one it only tries.
        if ((reconnecting != null || film?.isMoving == true) && (now.ended || now.failed)) return
        if (now.failed) return close(PlayerProblem.CantPlay)
        if (now.durationS > 0) {
            durationS = now.durationS
            positionS = now.positionS
        }
        val position = positionS
        // States can come merged, so a pause is a stopped player at a new place rather than a change from playing.
        when {
            position == null -> Unit
            !marked && WatchRules.isWatched(position, durationS) -> {
                marked = true
                save()
                outbox.setWatched(fileId, true)
            }
            now.playing && abs(position - savedAtS) >= SAVE_EVERY_S -> {
                reconnects = 0
                save()
            }
            !now.playing && !now.ended && position != savedAtS -> save()
        }
        if (now.ended) end()
    }

    // In a session, an end the room is nowhere near, as from a stream cut short, is the session's to undo: neither its
    // place nor a watched mark is kept. A person's skip counts once the room is there too.
    private fun isFalseEnd(now: PlayerState): Boolean {
        val seat = party ?: return false
        return now.ended && followed && !seat.isRoomsEnd(now.durationS) && seat.endedWithRoom.value !== player
    }

    private fun end() {
        ended = true
        save()
        _state.update { it.copy(ended = true) }
        if (!WatchRules.endedCountsAsWatched(positionS, durationS)) return
        if (!marked) {
            marked = true
            outbox.setWatched(fileId, true)
        }
        // The room moves everyone on with the host's Next episode.
        if (followed) return
        viewModelScope.launch {
            // Sent first: asked before the server knows this one is watched, it would answer with this one.
            outbox.flush()
            val next = (library.next(titleId) as? Outcome.Ok)?.value ?: nextLocalEpisode()
            if (next != null && next != fileId) _state.update { it.copy(nextFileId = next) }
        }
    }

    private fun nextLocalEpisode(): Int? {
        val choices = _state.value.episodes
        val index = choices.indexOfFirst { it.fileId == fileId }
        return if (index >= 0 && index + 1 < choices.size) choices[index + 1].fileId else null
    }

    private fun close(problem: PlayerProblem) {
        if (closed || marked && ended) return
        if (!ended) save()
        closed = true
        reconnecting?.cancel()
        player.close()
        _state.update { it.copy(loading = false, ended = false, problem = problem) }
    }

    private fun save() {
        val position = positionS ?: return
        outbox.save(fileId, position, durationS)
        savedAtS = position
    }

    public companion object {
        private const val SAVE_EVERY_S = 10.0

        // How often the server is asked while it is out of reach: on opening a file, and for a film already open.
        private const val START_TRIES = 3
        private const val RECONNECT_TRIES = 10
        private val RETRY_EVERY = 2.seconds

        // Losses in a row with no playing between them before the player gives up.
        private const val MOST_RECONNECTS = 3

        // One per part of the library session the player uses, as the constructor takes them.
        @Suppress("LongParameterList")
        public fun factory(
            library: LibraryRepository,
            streams: StreamUrls,
            outbox: ProgressOutbox,
            titleId: Int,
            fileId: Int,
            downloads: LocalDownloads,
            party: PartySeat,
            trackDefaults: suspend () -> PlaybackTracks,
            quality: QualityChoices,
            makePlayer: () -> MpvPlayer,
        ): ViewModelProvider.Factory = viewModelFactory {
            initializer {
                val player = makePlayer()
                PlayerViewModel(
                    library, streams, outbox, player, titleId, fileId, downloads,
                    output = player, party = party, trackDefaults = trackDefaults, quality = quality,
                )
            }
        }
    }
}

/**
 * Where to start: whichever of the server's saved place and the unsent [waiting] progress is newer by UTC clock,
 * or the start once watched.
 */
internal fun resumeAt(file: FileReply, waiting: PendingProgress?): Double {
    val serverAt = file.saved?.lastPlayed?.let(::parseInstantOrNull)
    val useWaiting = waiting != null && (serverAt == null || !waiting.at.isBefore(serverAt))
    return resumeAt(file.saved?.positionS, file.saved?.watched, if (useWaiting) waiting else null)
}

private fun parseInstantOrNull(text: String): Instant? = try {
    Instant.parse(text)
} catch (_: DateTimeException) {
    null
}

/** The same for a downloaded file with no connection: the place saved with the download stands for the server's. */
internal fun resumeAt(local: LocalVideo, waiting: PendingProgress?): Double = resumeAt(local.positionS, local.watched, waiting)

private fun resumeAt(savedS: Double?, savedWatched: Boolean?, waiting: PendingProgress?): Double {
    val watched = waiting?.watched ?: savedWatched ?: false
    return if (watched) 0.0 else waiting?.positionS ?: savedS ?: 0.0
}

internal fun problemOf(error: AppError): PlayerProblem = when (error) {
    is AppError.Api -> problemOf(error.code)
    AppError.SignedOut -> PlayerProblem.SignedOut
    is AppError.Unreachable, AppError.IdentityChanged -> PlayerProblem.Unreachable
    AppError.VersionMismatch, is AppError.Storage, is AppError.Unknown -> PlayerProblem.CantPlay
}

internal fun episodesOf(details: TitleDetailsView): List<EpisodeChoice> =
    details.seasons.sortedBy { it.number }.flatMap { season ->
        season.episodes.sortedBy { it.number }.mapNotNull { ep ->
            val id = ep.fileId ?: ep.parts?.firstOrNull { !it.missing }?.fileId ?: return@mapNotNull null
            if (ep.missing) return@mapNotNull null
            val tag = String.format(Locale.ROOT, "S%02dE%02d", season.number, ep.number)
            EpisodeChoice(fileId = id, label = tag, name = ep.name, watched = ep.watched)
        }
    }

internal const val DEFAULT_SUBTITLE_POS: Int = 100
internal const val NORMAL_VOLUME: Int = 100
internal const val MAX_VOLUME: Int = 200
private const val DELAY_STEPS_PER_S = 10.0
private const val SCALE_STEPS = 20.0
private const val MIN_SUBTITLE_SCALE = 0.5
private const val MAX_SUBTITLE_SCALE = 2.0

internal fun problemOf(code: ApiErrorCode): PlayerProblem = when (code) {
    ApiErrorCode.StreamStopped -> PlayerProblem.Stopped
    ApiErrorCode.FileMissing -> PlayerProblem.Gone
    ApiErrorCode.DriveUnavailable -> PlayerProblem.DriveOff
    ApiErrorCode.TooManyStreams -> PlayerProblem.TooMany
    ApiErrorCode.Unreachable -> PlayerProblem.Unreachable
    ApiErrorCode.NotFound -> PlayerProblem.NotShared
    ApiErrorCode.Unauthorized -> PlayerProblem.SignedOut
    else -> PlayerProblem.CantPlay
}
