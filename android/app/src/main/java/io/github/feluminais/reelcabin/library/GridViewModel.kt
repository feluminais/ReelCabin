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

/** [failed]: nothing could be read yet. Once something has been, a failure leaves it on screen. */
public data class GridState(
    val titles: List<TitleCard> = emptyList(),
    val loading: Boolean = true,
    val failed: Boolean = false,
) {
    val isEmpty: Boolean
        get() = !loading && !failed && titles.isEmpty()
}

/** Movies or Shows, or both by name: every title of [kinds], read again whenever the library changes. */
public class GridViewModel(
    private val library: LibraryRepository,
    private val kinds: List<MediaKind>,
    private val work: CoroutineDispatcher = Dispatchers.Default,
) : ViewModel() {
    private val _state = MutableStateFlow(GridState())
    public val state: StateFlow<GridState> = _state.asStateFlow()

    private var loading: Job? = null
    private var shown = false

    init {
        load()
        viewModelScope.launch { library.changed.collect { load() } }
    }

    public fun onRetry() {
        load()
    }

    private fun load() {
        loading?.cancel()
        loading = viewModelScope.launch {
            if (!shown) {
                val cached = cached()
                if (cached != null) {
                    shown = true
                    _state.update { it.copy(titles = cached, loading = false, failed = false) }
                }
            }
            val outcome = read()
            shown = shown || outcome is Outcome.Ok
            _state.update {
                it.copy(titles = (outcome as? Outcome.Ok)?.value ?: it.titles, loading = false, failed = !shown)
            }
        }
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
