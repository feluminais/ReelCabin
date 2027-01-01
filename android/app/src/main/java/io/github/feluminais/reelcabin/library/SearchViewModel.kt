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
import io.github.feluminais.reelcabin.net.OnlineState
import io.github.feluminais.reelcabin.net.SearchCandidate
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlin.time.Duration
import kotlin.time.Duration.Companion.milliseconds
import io.github.feluminais.reelcabin.net.SearchResults as ServerSearchResults

/**
 * A person a search found: one a library title credits, or one TMDB knows. [id] is TMDB's, or 0 or less for a person
 * known only by name. [department] is TMDB's word for what they do, such as "Acting". [inLibrary] counts the library
 * titles that credit them.
 */
public data class SearchPerson(
    val id: Int,
    val name: String,
    val department: String? = null,
    val profilePath: String? = null,
    val inLibrary: Int = 0,
)

public sealed interface SearchResults {
    /** Nothing typed. */
    public data object Idle : SearchResults

    public data object Searching : SearchResults

    /**
     * What matches: the library's [hits], [people], [genres], and titles the library doesn't have in [online].
     * [lookingOnline] while the server still asks TMDB. [onlineFailed] once it couldn't.
     */
    public data class Hits(
        val hits: List<SearchHit>,
        val people: List<SearchPerson> = emptyList(),
        val genres: List<String> = emptyList(),
        val online: List<SearchCandidate> = emptyList(),
        val lookingOnline: Boolean = false,
        val onlineFailed: Boolean = false,
    ) : SearchResults {
        internal val isEmpty: Boolean
            get() = hits.isEmpty() && people.isEmpty() && genres.isEmpty() && online.isEmpty()
    }

    public data object NoMatches : SearchResults

    public data object Failed : SearchResults
}

/**
 * Search: the library's titles, the people and genres in it, and what TMDB knows that match what is typed. The library
 * answers first, offline too. It asks once typing pauses for [pause], and TMDB after one more pause. A newer query
 * cancels the one on its way.
 *
 * A director or years narrow it. Each is typed in the search field's place, as the [entry]. With [filters] on nothing
 * is looked up here: the page of [BrowseTarget.Search] lists the titles.
 */
public class SearchViewModel(
    private val library: LibraryRepository,
    private val pause: Duration = PAUSE,
    private val work: CoroutineDispatcher = Dispatchers.Default,
) : ViewModel() {
    /** The search field's text, as snapshot state for the reason given at ConnectViewModel.form. */
    public var query: String by mutableStateOf("")
        private set

    /** The filter being typed in place of the query, or null. */
    public var entry: FilterEntry? by mutableStateOf(null)
        private set

    /** What is typed for [entry]: a name, or the digits of one year or two. */
    public var entryText: String by mutableStateOf("")
        private set

    public var filters: SearchFilters by mutableStateOf(SearchFilters())
        private set

    private val _results = MutableStateFlow<SearchResults>(SearchResults.Idle)
    public val results: StateFlow<SearchResults> = _results.asStateFlow()

    private var searching: Job? = null

    public fun onQueryChanged(text: String) {
        query = text
        look(text.takeIf { filters.isEmpty }.orEmpty(), ::search)
    }

    public fun onEntryOpened(kind: FilterEntry) {
        entry = kind
        onEntryChanged("")
    }

    public fun onEntryChanged(text: String) {
        when (entry) {
            null -> return
            FilterEntry.Director -> {
                entryText = text
                look(text, ::searchDirectors)
            }
            FilterEntry.Year, FilterEntry.Years -> {
                val years = if (entry == FilterEntry.Years) 2 else 1
                entryText = text.filter { it in '0'..'9' }.take(years * SearchFilters.YEAR_LENGTH)
                look("", ::searchDirectors)
            }
        }
    }

    /** Back to the query as it was. */
    public fun onEntryClosed() {
        entry = null
        entryText = ""
        onQueryChanged(query)
    }

    /** Takes what is typed for the entry. A name goes to the director it is of, once the search for it has answered. */
    public fun onEntryAdded() {
        val typed = entryText.trim()
        when (val kind = entry) {
            null -> Unit
            FilterEntry.Director -> if (typed.isNotEmpty()) {
                viewModelScope.launch {
                    searching?.join()
                    if (entry != kind || entryText.trim() != typed) return@launch
                    val found = (_results.value as? SearchResults.Hits)?.people.orEmpty()
                    val person = found.firstOrNull { it.name.words() == typed.words() } ?: found.singleOrNull()
                    add(filters.copy(director = SearchFilters.Director(person?.name ?: typed, person?.id ?: 0)))
                }
            }
            FilterEntry.Year, FilterEntry.Years ->
                SearchFilters.yearsOf(kind, typed)?.let { add(filters.copy(years = it)) }
        }
    }

    public fun onDirectorPicked(person: SearchPerson) {
        add(filters.copy(director = SearchFilters.Director(person.name, person.id)))
    }

    public fun onFiltersChanged(filters: SearchFilters) {
        this.filters = filters
        onQueryChanged(query)
    }

    private fun add(filters: SearchFilters) {
        this.filters = filters
        onEntryClosed()
    }

    private fun look(text: String, search: suspend (String) -> Unit) {
        searching?.cancel()
        if (text.isBlank()) {
            _results.value = SearchResults.Idle
            return
        }
        _results.value = SearchResults.Searching
        searching = viewModelScope.launch { search(text.trim()) }
    }

    private suspend fun searchDirectors(text: String) {
        delay(pause)
        val titles = library.allTitles()
        val local = SearchResults.Hits(emptyList(), withContext(work) { findPeople(titles, text, MAX_PEOPLE, directing = true) })
        val asks = text.length >= MIN_ONLINE_LENGTH && !library.unreachable
        if (asks) {
            _results.value = local.copy(lookingOnline = true)
            delay(pause)
        }
        val found = when (val outcome = if (asks) library.searchOnline(text) else null) {
            null -> local
            is Outcome.Ok -> local.copy(people = local.people.with(outcome.value.directors()))
            is Outcome.Err -> local.copy(onlineFailed = true)
        }
        _results.value = if (found.isEmpty && !found.onlineFailed) SearchResults.NoMatches else found
    }

    private suspend fun search(text: String) {
        delay(pause)
        val hits = when (val outcome = library.search(text)) {
            is Outcome.Ok -> outcome.value
            is Outcome.Err -> {
                _results.value = SearchResults.Failed
                return
            }
        }
        val titles = library.allTitles()
        val genres = withContext(work) { titles.flatMapTo(mutableSetOf()) { it.facts?.genres.orEmpty() } }
        val local = withContext(work) {
            SearchResults.Hits(hits, findPeople(titles, text, MAX_PEOPLE), findGenres(genres, text, MAX_GENRES))
        }
        if (text.length < MIN_ONLINE_LENGTH || library.unreachable) {
            _results.value = if (local.isEmpty) SearchResults.NoMatches else local
            return
        }
        if (!local.isEmpty) _results.value = local.copy(lookingOnline = true)
        delay(pause)
        val found = when (val outcome = library.searchOnline(text)) {
            is Outcome.Ok -> local.with(outcome.value, genres, text)
            is Outcome.Err -> local.copy(onlineFailed = true)
        }
        _results.value = if (found.isEmpty && !found.onlineFailed) SearchResults.NoMatches else found
    }

    public companion object {
        // Long enough to skip the letters of a word typed at speed, short enough to feel immediate.
        private val PAUSE = 300.milliseconds
        private const val MAX_PEOPLE = 6
        private const val MAX_GENRES = 4

        // Keep in step with MinOnlineQueryLength in SearchService.cs: the server asks TMDB nothing shorter.
        private const val MIN_ONLINE_LENGTH = 2

        private fun SearchResults.Hits.with(found: ServerSearchResults, known: Set<String>, text: String): SearchResults.Hits {
            // TMDB finds a title by names the library doesn't show. One that is in the library opens there.
            val (here, elsewhere) = found.online.partition { it.libraryTitleId != null }
            val alsoHere = here.map { result ->
                val title = result.candidate
                SearchHit(checkNotNull(result.libraryTitleId), title.kind, title.name, title.year, title.posterPath)
            }
            return copy(
                hits = (hits + alsoHere).distinctBy { it.titleId },
                people = people.with(found),
                genres = findGenres(known + found.genres.orEmpty(), text, MAX_GENRES),
                online = elsewhere.map { it.candidate },
                // With no TMDB key on the PC there is nothing to have failed.
                onlineFailed = found.state !in setOf(OnlineState.Ok, OnlineState.NoKey, OnlineState.TooShort),
            )
        }

        private fun ServerSearchResults.directors() = copy(people = people.orEmpty().filter { it.department == DIRECTING })

        /** The library's people with the photo TMDB has of them, then the people only TMDB found. */
        private fun List<SearchPerson>.with(found: ServerSearchResults): List<SearchPerson> {
            val online = found.people.orEmpty().associateBy { it.id }
            val known = map { person -> online[person.id]?.let { person.copy(profilePath = it.profilePath) } ?: person }
            val ids = mapTo(mutableSetOf()) { it.id }
            val more = online.values.filter { it.id !in ids }.map { SearchPerson(it.id, it.name, it.department, it.profilePath) }
            return (known + more).take(MAX_PEOPLE)
        }

        public fun factory(library: LibraryRepository): ViewModelProvider.Factory = viewModelFactory {
            initializer { SearchViewModel(library) }
        }
    }
}
