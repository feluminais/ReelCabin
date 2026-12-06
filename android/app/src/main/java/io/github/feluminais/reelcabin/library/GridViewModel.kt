package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.TitleCard
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** [failed]: nothing could be read yet. Once something has been, a failure leaves it on screen. */
public data class GridState(
    val titles: List<TitleCard> = emptyList(),
    val loading: Boolean = true,
    val failed: Boolean = false,
) {
    val isEmpty: Boolean
        get() = !loading && !failed && titles.isEmpty()
}

/** Movies or Shows: every title of one kind, read again whenever the library changes. */
public class GridViewModel(private val library: LibraryRepository, private val kind: MediaKind) : ViewModel() {
    private val _state = MutableStateFlow(GridState())
    public val state: StateFlow<GridState> = _state.asStateFlow()

    private var loading: Job? = null
    private var read = false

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
            if (!read) {
                val cached = library.cachedTitles(kind)
                if (cached != null) {
                    read = true
                    _state.update { it.copy(titles = cached, loading = false, failed = false) }
                }
            }
            val outcome = library.titles(kind)
            read = read || outcome is Outcome.Ok
            _state.update {
                it.copy(titles = (outcome as? Outcome.Ok)?.value ?: it.titles, loading = false, failed = !read)
            }
        }
    }

    public companion object {
        public fun factory(library: LibraryRepository, kind: MediaKind): ViewModelProvider.Factory = viewModelFactory {
            initializer { GridViewModel(library, kind) }
        }
    }
}
