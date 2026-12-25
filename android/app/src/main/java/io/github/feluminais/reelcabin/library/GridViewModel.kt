package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.TitleCard
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext

/**
 * [titles] are those that match [filter], and [options] what the titles offer it. [failed]: nothing could be read yet.
 * Once something has been, a failure leaves it on screen.
 */
public data class GridState(
    val titles: List<TitleCard> = emptyList(),
    val loading: Boolean = true,
    val failed: Boolean = false,
    val filter: TitleFilter = TitleFilter(),
    val options: FilterOptions = FilterOptions(),
) {
    val isEmpty: Boolean
        get() = !loading && !failed && titles.isEmpty()
}

/** Movies or Shows, or both by name: the titles of [kinds] that match the filter, read again whenever the library changes. */
public class GridViewModel(
    private val library: LibraryRepository,
    private val kinds: List<MediaKind>,
    private val work: CoroutineDispatcher = Dispatchers.Default,
) : ViewModel() {
    private val _state = MutableStateFlow(GridState())
    public val state: StateFlow<GridState> = _state.asStateFlow()

    // What the library has, before the filter.
    private var all: List<TitleCard> = emptyList()

    private var loading: Job? = null
    private var filtering: Job? = null
    private var shown = false

    init {
        load()
        viewModelScope.launch { library.changed.whileShown(_state).collect { load() } }
    }

    public fun onRetry() {
        load()
    }

    /** Kept for as long as the page's view model, which for Movies and Shows is the session. */
    public fun onFilter(filter: TitleFilter) {
        _state.update { it.copy(filter = filter) }
        filtering?.cancel()
        filtering = viewModelScope.launch { showMatching() }
    }

    private fun load() {
        loading?.cancel()
        loading = viewModelScope.launch {
            if (!shown) cached()?.let { show(it) }
            when (val outcome = read()) {
                is Outcome.Ok -> show(outcome.value)
                is Outcome.Err -> _state.update { it.copy(loading = false, failed = !shown) }
            }
        }
    }

    // The titles first: what they offer the filters takes a moment to work out for a large library.
    private suspend fun show(titles: List<TitleCard>) {
        all = titles
        shown = true
        showMatching()
        val options = withContext(work) { FilterOptions.of(titles.map { it.subject() }) }
        _state.update { it.copy(options = options) }
    }

    private suspend fun showMatching() {
        val titles = all
        val filter = _state.value.filter
        val matching = if (filter.count == 0) titles else withContext(work) { titles.filter { filter.matches(it.subject()) } }
        // Another filter, or newer titles, came meanwhile and show themselves.
        if (titles !== all) return
        _state.update { if (it.filter == filter) it.copy(titles = matching, loading = false, failed = false) else it }
    }

    private suspend fun cached(): List<TitleCard>? = kinds.map { library.cachedTitles(it) ?: return null }.together()

    private suspend fun read(): Outcome<List<TitleCard>> = Outcome.Ok(
        kinds.map { kind ->
            when (val outcome = library.titles(kind)) {
                is Outcome.Ok -> outcome.value
                is Outcome.Err -> return outcome
            }
        }.together(),
    )

    // The server gives each kind by name already.
    private suspend fun List<List<TitleCard>>.together(): List<TitleCard> =
        singleOrNull() ?: withContext(work) { flatten().sortedByName(TitleCard::name) }

    public companion object {
        public fun factory(library: LibraryRepository, vararg kinds: MediaKind): ViewModelProvider.Factory = viewModelFactory {
            initializer { GridViewModel(library, kinds.toList()) }
        }
    }
}
