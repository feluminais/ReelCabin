package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.CollectionView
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

/**
 * [list] is null until it could be read, and for good when the server is older than collections on the phone.
 * [failed]: nothing could be read yet. Once something has been, a failure leaves it on screen.
 */
public data class CollectionsState(
    val list: List<CollectionView>? = null,
    val loading: Boolean = true,
    val failed: Boolean = false,
)

public sealed interface CollectionEvent {
    /** The title is in the collection called [collection] now. */
    public data class Added(val collection: String) : CollectionEvent

    public data class Removed(val collection: String) : CollectionEvent

    public data class Deleted(val id: Int) : CollectionEvent

    /** Not saved: another device of the account changed the collection first. The state already shows how it is now. */
    public data object ChangedElsewhere : CollectionEvent

    /** Not saved: another device of the account deleted the collection first. */
    public data object DeletedElsewhere : CollectionEvent

    /** Not saved: the server couldn't be reached or didn't take the change. */
    public data object NotSaved : CollectionEvent
}

/**
 * The account's collections, read again whenever the library changes. An edit takes the [CollectionView] the viewer
 * was looking at, whose revision tells the server what the edit was made on.
 */
public class CollectionsViewModel(private val library: LibraryRepository) : ViewModel() {
    private val _state = MutableStateFlow(CollectionsState())
    public val state: StateFlow<CollectionsState> = _state.asStateFlow()

    private val _events = MutableSharedFlow<CollectionEvent>(extraBufferCapacity = 4)
    public val events: SharedFlow<CollectionEvent> = _events.asSharedFlow()

    // One read or edit at a time, so a read that started before an edit can't put back what was there.
    private val turn = Mutex()

    init {
        load()
        viewModelScope.launch { library.changed.collect { load() } }
    }

    public fun onRetry() {
        load()
    }

    /** Makes a collection, with the title [titleId] in it when one is given. */
    public fun onCreate(name: String, titleId: Int? = null) {
        val done = CollectionEvent.Added(name).takeIf { titleId != null }
        edit(done) { library.createCollection(name, listOfNotNull(titleId)) }
    }

    public fun onRename(collection: CollectionView, name: String) {
        edit(null) { library.renameCollection(collection, name) }
    }

    public fun onDelete(collection: CollectionView) {
        edit(CollectionEvent.Deleted(collection.id)) { library.deleteCollection(collection) }
    }

    public fun onAdd(collection: CollectionView, titleId: Int) {
        edit(CollectionEvent.Added(collection.name)) { library.addToCollection(collection, titleId) }
    }

    public fun onRemove(collection: CollectionView, titleId: Int) {
        edit(CollectionEvent.Removed(collection.name)) { library.removeFromCollection(collection, titleId) }
    }

    private fun load() {
        viewModelScope.launch { turn.withLock { read() } }
    }

    private fun edit(done: CollectionEvent?, change: suspend () -> Outcome<Unit>) {
        viewModelScope.launch {
            turn.withLock {
                val outcome = change()
                if (outcome is Outcome.Ok && done != null) _events.emit(done)
                read()
                if (outcome is Outcome.Err) _events.emit(problemOf(outcome.error))
            }
        }
    }

    private suspend fun read() {
        if (_state.value.list == null) {
            library.cachedCollections()?.let { kept -> _state.update { it.copy(list = kept, loading = false) } }
        }
        val outcome = library.collections()
        _state.update {
            when (outcome) {
                is Outcome.Ok -> CollectionsState(outcome.value, loading = false)
                is Outcome.Err -> it.copy(loading = false, failed = it.list == null)
            }
        }
    }

    private fun problemOf(error: AppError): CollectionEvent = when ((error as? AppError.Api)?.code) {
        ApiErrorCode.CollectionChanged -> CollectionEvent.ChangedElsewhere
        ApiErrorCode.NotFound -> CollectionEvent.DeletedElsewhere
        else -> CollectionEvent.NotSaved
    }

    public companion object {
        public fun factory(library: LibraryRepository): ViewModelProvider.Factory = viewModelFactory {
            initializer { CollectionsViewModel(library) }
        }
    }
}
