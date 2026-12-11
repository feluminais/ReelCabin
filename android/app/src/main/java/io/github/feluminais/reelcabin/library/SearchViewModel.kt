package io.github.feluminais.reelcabin.library

import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds

public sealed interface SearchResults {
    /** Nothing typed. */
    public data object Idle : SearchResults

    public data object Searching : SearchResults

    public data class Hits(val hits: List<SearchHit>) : SearchResults

    public data object NoMatches : SearchResults

    public data object Failed : SearchResults
}

/**
 * Search: the library's titles that match what is typed. It asks once typing pauses for [pause], and a newer query
 * cancels the one on its way.
 */
public class SearchViewModel(private val library: LibraryRepository, private val pause: Duration = PAUSE) : ViewModel() {
    /** The search field's text, as snapshot state for the reason given at ConnectViewModel.form. */
    public var query: String by mutableStateOf("")
        private set

    private val _results = MutableStateFlow<SearchResults>(SearchResults.Idle)
    public val results: StateFlow<SearchResults> = _results.asStateFlow()

    private var searching: Job? = null

    public fun onQueryChanged(text: String) {
        query = text
        searching?.cancel()
        if (text.isBlank()) {
            _results.value = SearchResults.Idle
            return
        }
        _results.value = SearchResults.Searching
        searching = viewModelScope.launch {
            delay(pause)
            _results.value = when (val outcome = library.search(text)) {
                is Outcome.Ok -> if (outcome.value.isEmpty()) SearchResults.NoMatches else SearchResults.Hits(outcome.value)
                is Outcome.Err -> SearchResults.Failed
            }
        }
    }

    public companion object {
        // Long enough to skip the letters of a word typed at speed, short enough to feel immediate.
        private val PAUSE = 300.milliseconds

        public fun factory(library: LibraryRepository): ViewModelProvider.Factory = viewModelFactory {
            initializer { SearchViewModel(library) }
        }
    }
}
