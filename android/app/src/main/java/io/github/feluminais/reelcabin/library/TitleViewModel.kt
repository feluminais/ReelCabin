package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.CastMember
import io.github.feluminais.reelcabin.net.EpisodeRow
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.player.PendingProgress
import io.github.feluminais.reelcabin.player.ProgressOutbox
import io.github.feluminais.reelcabin.player.WatchRules
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.util.Locale
import kotlin.math.floor

/**
 * [season] is the number of the season listed. [nextFileId]: the file the server says to play next, if any. [gone]:
 * the title is no longer shared. [failed]: nothing could be read yet. [people] made it: its directors, then its cast.
 * [similar]: library titles like it.
 */
public data class TitleState(
    val title: TitleDetailsView? = null,
    val season: Int? = null,
    val nextFileId: Int? = null,
    val loading: Boolean = true,
    val failed: Boolean = false,
    val gone: Boolean = false,
    val people: List<TitlePerson> = emptyList(),
    val similar: List<TitleCard> = emptyList(),
) {
    val episodes: List<EpisodeRow>
        get() = title?.seasons?.firstOrNull { it.number == season }?.episodes.orEmpty()
}

/** Someone who made a title. [role] is the character they play, null for a director and when the server didn't say. */
public data class TitlePerson(
    val id: Int,
    val name: String,
    val role: String? = null,
    val profilePath: String? = null,
    val director: Boolean = false,
)

public sealed interface TitleEvent {
    /** A watched mark didn't reach the server. The page shows it as it was. */
    public data object MarkNotSaved : TitleEvent
}

/**
 * One title: its seasons and episodes, or its files, each with whether it was watched and where it stopped.
 *
 * @param waiting progress the server doesn't have yet, by file. It shows over the server's answer, so a film just
 *   played shows where it stopped as the page comes back.
 */
public class TitleViewModel(
    private val library: LibraryRepository,
    private val titleId: Int,
    private val waiting: StateFlow<Map<Int, PendingProgress>> = MutableStateFlow(emptyMap()),
    private val outbox: ProgressOutbox? = null,
) : ViewModel() {
    private val _state = MutableStateFlow(TitleState())
    public val state: StateFlow<TitleState> = _state.asStateFlow()

    private val _events = MutableSharedFlow<TitleEvent>(extraBufferCapacity = 1)
    public val events: SharedFlow<TitleEvent> = _events.asSharedFlow()

    // The season the viewer picked, which a reload keeps.
    private var chosen: Int? = null
    private var loading: Job? = null

    // The title as the server last sent it.
    private var loaded: TitleDetailsView? = null

    // Everyone in the cast with their parts and photos, asked for once. Until then the names the title itself carries.
    private var cast: List<CastMember>? = null
    private var shown = false
    private var shownBefore = false

    init {
        load()
        viewModelScope.launch { library.changed.whileShown(_state).collect { load() } }
        viewModelScope.launch {
            var before = waiting.value
            waiting.collect { now ->
                show()
                // Once the server has a file's progress, it is the one to read, unless the player is over the page.
                val sent = before.keys - now.keys
                before = now
                if (shown && loaded?.fileIds()?.any(sent::contains) == true) load()
            }
        }
    }

    /** The page came into view, as when the player over it closed. The first time, it is already loading. */
    public fun onShown() {
        shown = true
        show()
        if (shownBefore) load()
        shownBefore = true
    }

    public fun onHidden() {
        shown = false
    }

    public fun onRetry() {
        load()
    }

    public fun onSeasonPicked(number: Int) {
        chosen = number
        _state.update { it.copy(season = number) }
    }

    /** Shown at once, then queued through [outbox] (survives offline and resolves by UTC clock) or sent directly. */
    public fun onWatchedChanged(fileId: Int, watched: Boolean) {
        if (outbox != null) {
            outbox.setWatched(fileId, watched)
            show()
            return
        }
        loaded = loaded?.marked(fileId, watched)
        show()
        viewModelScope.launch {
            if (library.setWatched(fileId, watched) is Outcome.Err) _events.tryEmit(TitleEvent.MarkNotSaved)
            load()
        }
    }

    private fun load() {
        loading?.cancel()
        loading = viewModelScope.launch {
            if (loaded == null) {
                val cached = library.cachedTitle(titleId)
                if (cached != null) {
                    loaded = cached
                    _state.value = TitleState(
                        cached.withWaiting(waiting.value),
                        seasonToList(cached.seasons, chosen, nextFileId = null),
                        nextFileId = null,
                        loading = false,
                        people = peopleOf(cached, cast),
                    )
                }
            }
            when (val outcome = library.title(titleId)) {
                is Outcome.Err -> _state.update { it.copy(loading = false, failed = it.title == null) }
                is Outcome.Ok -> {
                    val title = outcome.value
                    if (title == null) {
                        loaded = null
                        _state.value = TitleState(loading = false, gone = true)
                        return@launch
                    }
                    // With no answer, the season falls back to the first with a file.
                    val next = (library.next(titleId) as? Outcome.Ok)?.value
                    loaded = title
                    _state.value = TitleState(
                        title.withWaiting(waiting.value),
                        seasonToList(title.seasons, chosen, next),
                        next,
                        loading = false,
                        people = peopleOf(title, cast),
                        similar = _state.value.similar,
                    )
                    launch { askSimilar() }
                    askCast(title)
                }
            }
        }
    }

    private suspend fun askCast(title: TitleDetailsView) {
        val tmdbId = title.tmdbId ?: return
        if (cast != null) return
        val found = (library.titleWithCast(tmdbId, title.kind) as? Outcome.Ok)?.value?.cast ?: return
        cast = found
        _state.update { it.copy(people = peopleOf(title, found)) }
    }

    // Asked with every load, since a title can be added, watched or unshared meanwhile. With no answer the row stays.
    private suspend fun askSimilar() {
        val found = (library.similar(titleId) as? Outcome.Ok)?.value ?: return
        _state.update { it.copy(similar = found) }
    }

    private fun show() {
        val title = loaded ?: return
        _state.update { it.copy(title = title.withWaiting(waiting.value)) }
    }

    public companion object {
        public fun factory(
            library: LibraryRepository,
            titleId: Int,
            waiting: StateFlow<Map<Int, PendingProgress>>,
            outbox: ProgressOutbox? = null,
        ): ViewModelProvider.Factory = viewModelFactory {
            initializer { TitleViewModel(library, titleId, waiting, outbox) }
        }
    }
}

/**
 * The season the page lists: the one the viewer picked, else the one holding the episode to play next, else the first
 * that has a file, else the first.
 *
 * Keep in step with TitleViewModel.Select in TitleViewModel.cs, so a title opens on the same season on both.
 */
internal fun seasonToList(seasons: List<SeasonView>, chosen: Int?, nextFileId: Int?): Int? =
    (
        seasons.firstOrNull { it.number == chosen }
            ?: seasons.firstOrNull { season -> nextFileId != null && season.episodes.any { it.fileId == nextFileId } }
            ?: seasons.firstOrNull { season -> season.episodes.any { it.fileId != null } }
            ?: seasons.firstOrNull()
        )?.number

/** Directors first, then the cast as [cast] has it, or the names the title carries before it has arrived. */
private fun peopleOf(title: TitleDetailsView, cast: List<CastMember>?): List<TitlePerson> {
    val directors = title.facts?.directors.orEmpty().map { TitlePerson(it.id, it.name, director = true) }
    val actors = cast?.takeIf { it.isNotEmpty() }?.map { TitlePerson(it.id, it.name, it.role, it.profilePath) }
        ?: title.facts?.cast.orEmpty().map { TitlePerson(it.id, it.name) }
    return directors + actors.take(MAX_CAST)
}

private fun TitleDetailsView.fileIds(): Set<Int> =
    seasons.flatMap { season -> season.episodes.mapNotNull { it.fileId } }.toSet() + files.map { it.fileId }

/** Each file's progress that hasn't reached the server, over what the server said. */
private fun TitleDetailsView.withWaiting(waiting: Map<Int, PendingProgress>): TitleDetailsView {
    if (waiting.isEmpty()) return this
    return copy(
        seasons = seasons.map { season ->
            season.copy(
                episodes = season.episodes.map { episode ->
                    val entry = episode.fileId?.let(waiting::get) ?: return@map episode
                    val duration = entry.durationS.takeIf { it > 0 } ?: episode.durationS
                    val rawPosition = entry.positionS ?: episode.positionS
                    val position = if (entry.watched == false && entry.positionS == null && WatchRules.isWatched(rawPosition, duration)) {
                        0.0
                    } else {
                        rawPosition
                    }
                    episode.copy(positionS = position, durationS = duration, watched = entry.watched ?: episode.watched)
                },
            )
        },
        files = files.map { file ->
            val entry = waiting[file.fileId] ?: return@map file
            val duration = entry.durationS.takeIf { it > 0 } ?: file.durationS
            val rawPosition = entry.positionS ?: file.positionS
            val position = if (entry.watched == false && entry.positionS == null && WatchRules.isWatched(rawPosition, duration)) {
                0.0
            } else {
                rawPosition
            }
            file.copy(positionS = position, durationS = duration, watched = entry.watched ?: file.watched)
        },
    )
}

private fun TitleDetailsView.marked(fileId: Int, watched: Boolean): TitleDetailsView = copy(
    seasons = seasons.map { season ->
        season.copy(episodes = season.episodes.map { if (it.fileId == fileId) it.copy(watched = watched) else it })
    },
    files = files.map { if (it.fileId == fileId) it.copy(watched = watched) else it },
)

/** What a row says about its file. */
public sealed interface FileStatus {
    public data object NoFile : FileStatus

    public data object Missing : FileStatus

    public data object Watched : FileStatus

    public data class StoppedAt(val time: String) : FileStatus

    public data object Unwatched : FileStatus
}

/** Keep in step with LibraryEpisodeOf in TitleViewModel.cs: the order the states are checked in. */
public fun statusOf(fileId: Int?, missing: Boolean, watched: Boolean, positionS: Double): FileStatus = when {
    fileId == null -> FileStatus.NoFile
    missing -> FileStatus.Missing
    watched -> FileStatus.Watched
    positionS > 0 -> FileStatus.StoppedAt(timeText(positionS))
    else -> FileStatus.Unwatched
}

/**
 * "23:10", or "1:02:10" from an hour on. Keep in step with TimeText.Format in TitleItems.cs, including its limit,
 * ProgressStore.MaxSeconds: a position past it is one the server never keeps.
 */
public fun timeText(seconds: Double): String {
    val total = floor(seconds.coerceIn(0.0, MAX_SECONDS)).toLong()
    val hours = total / SECONDS_PER_HOUR
    val minutes = total % SECONDS_PER_HOUR / SECONDS_PER_MINUTE
    val rest = total % SECONDS_PER_MINUTE
    return if (hours >= 1) {
        String.format(Locale.ROOT, "%d:%02d:%02d", hours, minutes, rest)
    } else {
        String.format(Locale.ROOT, "%d:%02d", minutes, rest)
    }
}

// A row of faces to scroll, not the whole credits.
private const val MAX_CAST = 30
private const val SECONDS_PER_MINUTE = 60L
private const val SECONDS_PER_HOUR = 3600L
private const val MAX_SECONDS = 10.0 * 24 * 60 * 60

/**
 * What the page's main button plays: [label] is "S01E07" for an episode, null for a film's file. [positionS] above 0
 * means it resumes there.
 */
public data class PlayTarget(val fileId: Int, val label: String?, val positionS: Double)

/**
 * The file the main button plays: the one the server says is next, else the first started and unwatched, else the
 * first with a file on disk. Null when nothing can play.
 *
 * When [downloadedFileIds] is non-null (offline), only files in that set are considered playable.
 */
public fun playTarget(title: TitleDetailsView, nextFileId: Int?, downloadedFileIds: Set<Int>? = null): PlayTarget? {
    val allowed: (Int) -> Boolean = { id -> downloadedFileIds == null || id in downloadedFileIds }
    val episodes = title.seasons.flatMap { it.episodes }.filter { ep -> ep.fileId != null && !ep.missing && allowed(ep.fileId) }
    if (episodes.isNotEmpty()) {
        val episode = episodes.firstOrNull { it.fileId == nextFileId }
            ?: episodes.firstOrNull { it.positionS > 0 && !it.watched }
            ?: episodes.firstOrNull { !it.watched }
            ?: episodes.first()
        val label = String.format(Locale.ROOT, "S%02dE%02d", episode.season, episode.number)
        return PlayTarget(checkNotNull(episode.fileId), label, if (episode.watched) 0.0 else episode.positionS)
    }
    val files = title.files.filter { !it.missing && allowed(it.fileId) }
    val file = files.firstOrNull { it.fileId == nextFileId }
        ?: files.firstOrNull { it.positionS > 0 && !it.watched }
        ?: files.firstOrNull()
        ?: return null
    return PlayTarget(file.fileId, null, if (file.watched) 0.0 else file.positionS)
}
