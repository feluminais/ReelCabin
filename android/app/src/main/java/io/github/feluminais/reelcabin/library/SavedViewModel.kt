package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.net.SavedPlaces
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.WatchlistEntry
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock

/** A title as TMDB knows it, whether or not the library has it. */
public data class TitleKey(public val kind: TitleKind, public val tmdbId: Int)

internal val WatchlistEntry.key: TitleKey
    get() = TitleKey(kind, tmdbId)

internal val SearchCandidate.key: TitleKey
    get() = TitleKey(kind, tmdbId)

/** How the saved titles are ordered. Keep in step with Sorts in WatchlistViewModel.cs. */
public enum class SavedSort { Added, Name, Year, Rating }

/**
 * [list], newest first, is null until it could be read, and for good when the server is older than Saved on the phone.
 * [shown] are those that match [filter], as [sort] orders them. [failed]: nothing could be read yet.
 *
 * @property busy the titles being saved or taken off right now.
 * @property notSaved the title whose last change from its sheet wasn't saved.
 */
public data class SavedState(
    val list: List<WatchlistEntry>? = null,
    val shown: List<WatchlistEntry> = emptyList(),
    val loading: Boolean = true,
    val failed: Boolean = false,
    val sort: SavedSort = SavedSort.Added,
    val filter: TitleFilter = TitleFilter(),
    val options: FilterOptions = FilterOptions(),
    val busy: Set<TitleKey> = emptySet(),
    val notSaved: TitleKey? = null,
) {
    public fun holds(title: TitleKey): Boolean = entry(title) != null

    internal fun entry(title: TitleKey): WatchlistEntry? = list?.firstOrNull { it.key == title }
}

/** What came of a removal that isn't on screen already. */
public sealed interface SavedEvent {
    /** [places] is what Undo puts back. */
    public data class Removed(val title: TitleKey, val name: String, val places: SavedPlaces) : SavedEvent

    public data object NotSaved : SavedEvent
}

/**
 * The account's saved titles, read again whenever the library changes.
 *
 * @param downloads what the phone has of each library title, by its id.
 */
public class SavedViewModel(
    private val library: LibraryRepository,
    private val downloads: StateFlow<Map<Int, DownloadBadge>> = MutableStateFlow(emptyMap()),
) : ViewModel() {
    private val _state = MutableStateFlow(SavedState())
    public val state: StateFlow<SavedState> = _state.asStateFlow()

    private val _events = MutableSharedFlow<SavedEvent>(extraBufferCapacity = 4)
    public val events: SharedFlow<SavedEvent> = _events.asSharedFlow()

    // One read or edit at a time, so a read that started before an edit can't put back what was there.
    private val turn = Mutex()

    init {
        load()
        viewModelScope.launch { library.changed.whileShown(_state).collect { load() } }
        viewModelScope.launch { downloads.drop(1).collect { show { it } } }
    }

    public fun onRetry() {
        load()
    }

    public fun onSort(sort: SavedSort) {
        show { it.copy(sort = sort) }
    }

    public fun onFilter(filter: TitleFilter) {
        show { it.copy(filter = filter) }
    }

    /** Saves the title, or takes it off the list when it is on it. The sheet it is done from shows how that went. */
    public fun onToggle(title: TitleKey) {
        edit(title) {
            val outcome = if (_state.value.holds(title)) library.unsave(title) else library.save(title)
            read()
            _state.update { it.copy(notSaved = title.takeIf { outcome is Outcome.Err }) }
        }
    }

    /** Takes a title off the list. [SavedEvent.Removed] offers it back. */
    public fun onRemove(title: TitleKey) {
        val name = _state.value.entry(title)?.name ?: return
        edit(title) {
            val outcome = library.unsave(title)
            read()
            _events.emit(
                when (outcome) {
                    is Outcome.Ok -> SavedEvent.Removed(title, name, outcome.value)
                    is Outcome.Err -> SavedEvent.NotSaved
                },
            )
        }
    }

    public fun onUndo(removed: SavedEvent.Removed) {
        edit(removed.title) {
            val outcome = library.save(removed.title, removed.places)
            read()
            if (outcome is Outcome.Err) _events.emit(SavedEvent.NotSaved)
        }
    }

    private fun load() {
        viewModelScope.launch { turn.withLock { read() } }
    }

    private fun edit(title: TitleKey, change: suspend () -> Unit) {
        if (title in _state.value.busy) return
        _state.update { it.copy(busy = it.busy + title, notSaved = null) }
        viewModelScope.launch {
            turn.withLock { change() }
            _state.update { it.copy(busy = it.busy - title) }
        }
    }

    private suspend fun read() {
        if (_state.value.list == null) library.cachedSaved()?.let { kept -> show { it.copy(list = kept, loading = false) } }
        when (val outcome = library.saved()) {
            is Outcome.Ok -> show { it.copy(list = outcome.value, loading = false, failed = false) }
            is Outcome.Err -> _state.update { it.copy(loading = false, failed = it.list == null) }
        }
    }

    /** Applies [change] with what the page shows worked out again. */
    private fun show(change: (SavedState) -> SavedState) {
        val badges = downloads.value
        fun WatchlistEntry.subject(): FilterSubject {
            val badge = badges[libraryTitleId] ?: DownloadBadge.None
            return FilterSubject(name, kind, year, rating, facts, downloaded = badge != DownloadBadge.None)
        }
        _state.update { before ->
            val next = change(before)
            val all = next.list.orEmpty()
            next.copy(
                shown = all.filter { next.filter.matches(it.subject()) }.sortedAs(next.sort),
                options = if (next.list == before.list) next.options else FilterOptions.of(all.map { it.subject() }),
            )
        }
    }

    private fun List<WatchlistEntry>.sortedAs(sort: SavedSort): List<WatchlistEntry> = when (sort) {
        SavedSort.Added -> this
        SavedSort.Name -> sortedByName { it.name }
        SavedSort.Year -> sortedByDescending { it.year ?: Int.MIN_VALUE }
        SavedSort.Rating -> sortedByDescending { it.rating ?: Double.NEGATIVE_INFINITY }
    }

    public companion object {
        public fun factory(library: LibraryRepository, downloads: StateFlow<Map<Int, DownloadBadge>>): ViewModelProvider.Factory =
            viewModelFactory {
                initializer { SavedViewModel(library, downloads) }
            }
    }
}
