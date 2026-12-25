package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.CollectionLook
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.net.TitleCard
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.text.Collator

/** How the collections and the titles in them are ordered. [Custom] is the order the viewer gave them. */
public enum class CollectionSort { Custom, Name }

/**
 * [list], in the custom order, is null until it could be read, and for good when the server is older than collections
 * on the phone. [failed]: nothing could be read yet. Once something has been, a failure leaves it on screen.
 */
public data class CollectionsState(
    val list: List<CollectionView>? = null,
    val loading: Boolean = true,
    val failed: Boolean = false,
    val sort: CollectionSort = CollectionSort.Custom,
) {
    /** [list] and the titles in each as [sort] orders them. Sorting by name leaves the custom order as it is. */
    val sorted: List<CollectionView>? = when (sort) {
        CollectionSort.Custom -> list
        CollectionSort.Name -> list?.map { it.copy(titles = it.titles.sortedByName(TitleCard::name)) }?.sortedByName(CollectionView::name)
    }
}

public sealed interface CollectionEvent {
    /** The title is in the collection called [collection] now. */
    public data class Added(val collection: String) : CollectionEvent

    public data class Removed(val collection: String) : CollectionEvent

    public data class Deleted(val id: Int) : CollectionEvent

    /** Not saved: another device of the account changed the collection first. The state already shows how it is now. */
    public data object ChangedElsewhere : CollectionEvent

    /** Not saved: another device of the account deleted the collection first. */
    public data object DeletedElsewhere : CollectionEvent

    /** Not saved: the server is older than this kind of change. */
    public data object ServerBehind : CollectionEvent

    /** Not saved: the server couldn't be reached or didn't take the change. */
    public data object NotSaved : CollectionEvent
}

/**
 * The account's collections, read again whenever the library changes. An edit takes the [CollectionView] the viewer
 * was looking at, whose revision tells the server what the edit was made on. What the page can work out itself shows
 * before the server has answered: an order, a folder's color, a title ticked.
 */
public class CollectionsViewModel(private val library: LibraryRepository) : ViewModel() {
    private val _state = MutableStateFlow(CollectionsState())
    public val state: StateFlow<CollectionsState> = _state.asStateFlow()

    private val _events = MutableSharedFlow<CollectionEvent>(extraBufferCapacity = 4)
    public val events: SharedFlow<CollectionEvent> = _events.asSharedFlow()

    // One read or edit at a time, so a read that started before an edit can't put back what was there.
    private val turn = Mutex()

    // Edits still to get their turn. Until the last one has, what the server has is older than what shows.
    private var waiting = 0

    init {
        load()
        viewModelScope.launch { library.changed.whileShown(_state).collect { load() } }
    }

    public fun onRetry() {
        load()
    }

    public fun onSort(sort: CollectionSort) {
        _state.update { it.copy(sort = sort) }
    }

    /** Puts the collections in the order of [ids]. */
    public fun onReorder(ids: List<Int>) {
        edit(null, now = { list -> list.inOrder(ids) { it.id } }) { library.reorderCollections(ids) }
    }

    /** Puts the titles of the collection [id] in the order of [titleIds]. */
    public fun onReorderTitles(id: Int, titleIds: List<Int>) {
        edit(null, id, now = { list -> list.change(id) { it.copy(titles = it.titles.inOrder(titleIds) { card -> card.titleId }) } }) {
            library.reorderCollection(id, titleIds)
        }
    }

    /** Gives the folder a [color], as in [CollectionLook]. */
    public fun onColor(id: Int, color: String?) {
        edit(null, id, now = { list -> list.change(id) { it.copy(look = CollectionLook(color)) } }) {
            library.setCollectionColor(id, color)
        }
    }

    /** Adds [title] to the collection, or takes it out when it is in there. Only a failure is told. */
    public fun onToggle(id: Int, title: TitleCard) {
        val collection = _state.value.list?.firstOrNull { it.id == id } ?: return
        val holds = collection.titles.any { it.titleId == title.titleId }
        val titles = if (holds) collection.titles.filter { it.titleId != title.titleId } else collection.titles + title
        edit(null, id, now = { list -> list.change(id) { it.copy(titles = titles) } }) {
            if (holds) library.removeFromCollection(collection, title.titleId) else library.addToCollection(collection, title.titleId)
        }
    }

    /** Makes a collection, with the title [titleId] in it when one is given. */
    public fun onCreate(name: String, titleId: Int? = null) {
        val done = CollectionEvent.Added(name).takeIf { titleId != null }
        edit(done) { library.createCollection(name, listOfNotNull(titleId)) }
    }

    public fun onRename(collection: CollectionView, name: String) {
        edit(null, collection.id) { library.renameCollection(collection, name) }
    }

    public fun onDelete(collection: CollectionView) {
        edit(CollectionEvent.Deleted(collection.id), collection.id) { library.deleteCollection(collection) }
    }

    public fun onAdd(collection: CollectionView, titleId: Int) {
        edit(CollectionEvent.Added(collection.name), collection.id) { library.addToCollection(collection, titleId) }
    }

    public fun onRemove(collection: CollectionView, titleId: Int) {
        edit(CollectionEvent.Removed(collection.name), collection.id) { library.removeFromCollection(collection, titleId) }
    }

    private fun load() {
        viewModelScope.launch { turn.withLock { read() } }
    }

    /** Makes [change], to the collection [id] when it is about one. [now] is what it does to the list, shown at once. */
    private fun edit(
        done: CollectionEvent?,
        id: Int? = null,
        now: ((List<CollectionView>) -> List<CollectionView>)? = null,
        change: suspend () -> Outcome<Unit>,
    ) {
        if (now != null) _state.update { state -> state.copy(list = state.list?.let(now)) }
        waiting++
        viewModelScope.launch {
            turn.withLock {
                waiting--
                val outcome = change()
                if (outcome is Outcome.Ok && done != null) _events.emit(done)
                // After a failure at once: the page must not keep showing what wasn't saved.
                read(always = outcome is Outcome.Err)
                if (outcome is Outcome.Err) _events.emit(problemOf(outcome.error, id))
            }
        }
    }

    /** Shows what the server has, unless an edit waits, which reads again after its turn. */
    private suspend fun read(always: Boolean = false) {
        if (waiting > 0 && !always) return
        if (_state.value.list == null) {
            library.cachedCollections()?.let { kept -> _state.update { it.copy(list = kept, loading = false) } }
        }
        val outcome = library.collections()
        if (waiting > 0 && !always) return
        _state.update {
            when (outcome) {
                is Outcome.Ok -> CollectionsState(outcome.value, loading = false, sort = it.sort)
                is Outcome.Err -> it.copy(loading = false, failed = it.list == null)
            }
        }
    }

    // Asked for after the list was read again. A collection that is still there was not what the server didn't find.
    private fun problemOf(error: AppError, id: Int?): CollectionEvent = when ((error as? AppError.Api)?.code) {
        ApiErrorCode.CollectionChanged -> CollectionEvent.ChangedElsewhere
        ApiErrorCode.NotFound -> {
            val here = id == null || _state.value.list.orEmpty().any { it.id == id }
            if (here) CollectionEvent.ServerBehind else CollectionEvent.DeletedElsewhere
        }
        else -> CollectionEvent.NotSaved
    }

    public companion object {
        public fun factory(library: LibraryRepository): ViewModelProvider.Factory = viewModelFactory {
            initializer { CollectionsViewModel(library) }
        }
    }
}

private fun List<CollectionView>.change(id: Int, change: (CollectionView) -> CollectionView): List<CollectionView> =
    map { if (it.id == id) change(it) else it }

/** In the order of [ids]. One that isn't named keeps to the end. */
private fun <T> List<T>.inOrder(ids: List<Int>, id: (T) -> Int): List<T> {
    val places = ids.withIndex().associate { (place, item) -> item to place }
    return sortedBy { places[id(it)] ?: Int.MAX_VALUE }
}

/** By name as the phone's language orders names, upper and lower case alike. */
internal fun <T> List<T>.sortedByName(name: (T) -> String): List<T> {
    val order = Collator.getInstance().apply { strength = Collator.SECONDARY }
    return sortedWith { a, b -> order.compare(name(a), name(b)) }
}
