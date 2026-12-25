package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.net.PersonDetails
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleKind
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.drop
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext

/** What a browse page is about. */
public sealed interface BrowseTarget {
    /** [id] is TMDB's, or 0 or less for a person known only by name. */
    public data class Person(val id: Int, val name: String) : BrowseTarget

    public data class Genre(val name: String) : BrowseTarget

    /** What a search was narrowed to: [filters], and [text] in the name unless it is empty. */
    public data class Search(val filters: SearchFilters, val text: String) : BrowseTarget
}

/** A library title on a browse page, with the part its person had in it when that is known. */
public data class BrowseTitle(val card: TitleCard, val role: String? = null)

/**
 * [library]: the titles the library has, newest first. [online]: the ones it doesn't, most voted first, empty while
 * [lookingOnline] and when the server couldn't say, [onlineFailed]. Both hold what matches [filter], and [options] is
 * what all of them offer it. [person] is who the page is about, once known.
 */
public data class BrowseState(
    val library: List<BrowseTitle> = emptyList(),
    val online: List<SearchCandidate> = emptyList(),
    val person: PersonDetails? = null,
    val loading: Boolean = true,
    val lookingOnline: Boolean = true,
    val onlineFailed: Boolean = false,
    val filter: TitleFilter = TitleFilter(),
    val options: FilterOptions = FilterOptions(),
) {
    val isEmpty: Boolean
        get() = !loading && !lookingOnline && !onlineFailed && library.isEmpty() && online.isEmpty()
}

/**
 * The page of a person, a genre or a filtered search: the library titles that belong to it, from what the phone keeps,
 * and the titles the library doesn't have, from the server's search.
 *
 * @param downloads what the phone has of each title, by its id.
 */
public class BrowseViewModel(
    private val library: LibraryRepository,
    public val target: BrowseTarget,
    private val downloads: StateFlow<Map<Int, DownloadBadge>> = MutableStateFlow(emptyMap()),
    private val kept: KeptFilters = KeptFilters { 0 },
    private val work: CoroutineDispatcher = Dispatchers.Default,
) : ViewModel() {
    private val _state = MutableStateFlow(BrowseState(filter = kept.current()))
    public val state: StateFlow<BrowseState> = _state.asStateFlow()

    private var titles: List<TitleCard> = emptyList()
    private var credits: List<SearchCandidate> = emptyList()
    private var asking: Job? = null
    private val turn = Mutex()

    // Everything the page lists, before the filter.
    private val listed = MutableStateFlow<List<FilterSubject>>(emptyList())

    init {
        viewModelScope.launch { readLibrary() }
        viewModelScope.launch { library.changed.whileShown(_state).collect { readLibrary() } }
        viewModelScope.launch { downloads.drop(1).collect { show { it } } }
        viewModelScope.launch {
            listed.collectLatest { subjects ->
                val options = withContext(work) { FilterOptions.of(subjects) }
                _state.update { it.copy(options = options) }
            }
        }
        askOnline()
    }

    public fun onFilter(filter: TitleFilter) {
        // At once: the page may be left before the lists are worked out.
        _state.update { it.copy(filter = filter) }
        viewModelScope.launch { show { it } }
    }

    /** The page went out of sight. One opened from it starts with its filters. */
    public fun onLeft() {
        kept.keep(_state.value.filter)
    }

    public fun onRetry() {
        askOnline()
    }

    private suspend fun readLibrary() {
        titles = library.allTitles()
        show { it.copy(loading = false) }
    }

    private fun askOnline() {
        if (target is BrowseTarget.Person && target.id <= 0) {
            viewModelScope.launch { show { it.copy(lookingOnline = false) } }
            return
        }
        asking?.cancel()
        asking = viewModelScope.launch {
            show { it.copy(lookingOnline = true, onlineFailed = false) }
            val outcome = when (target) {
                is BrowseTarget.Genre -> library.discover(TitleFilter(genre = target.name))
                is BrowseTarget.Search -> library.discover(target.filters.titles(target.text), target.filters.director?.id ?: 0)
                is BrowseTarget.Person -> {
                    // Who they are shows as soon as it is known. Without it the page still lists their titles.
                    val who = async { library.person(target.id) }
                    launch { (who.await() as? Outcome.Ok)?.value?.let { person -> show { it.copy(person = person) } } }
                    when (val found = library.personCredits(target.id)) {
                        is Outcome.Ok -> Outcome.Ok((found.value.acting + found.value.directing).sortedByDescending { it.voteCount })
                        is Outcome.Err -> found
                    }
                }
            }
            if (outcome is Outcome.Ok) credits = outcome.value.distinctBy { it.kind to it.tmdbId }
            show { it.copy(lookingOnline = false, onlineFailed = outcome is Outcome.Err) }
        }
    }

    /** Applies [change] with the two lists worked out again from what is known now, one change after another. */
    private suspend fun show(change: (BrowseState) -> BrowseState) {
        turn.withLock {
            val next = change(_state.value)
            val known = titles
            val found = credits
            val badges = downloads.value
            val lists = withContext(work) { listsOf(known, found, badges, next.filter) }
            listed.value = lists.subjects
            _state.update { next.copy(library = lists.library, online = lists.online, filter = it.filter, options = it.options) }
        }
    }

    private class Lists(val library: List<BrowseTitle>, val online: List<SearchCandidate>, val subjects: List<FilterSubject>)

    private fun listsOf(
        titles: List<TitleCard>,
        credits: List<SearchCandidate>,
        badges: Map<Int, DownloadBadge>,
        filter: TitleFilter,
    ): Lists {
        val byId = credits.associateBy { it.kind to it.tmdbId }
        val asked = (target as? BrowseTarget.Search)?.let { it.filters.titles(it.text) }
        val here = titles.mapNotNull { card ->
            val credit = card.tmdbId?.let { byId[card.kind to it] }
            val belongs = when (target) {
                is BrowseTarget.Genre -> card.hasGenre(target.name)
                is BrowseTarget.Person -> credit != null || card.credits(target.id, target.name)
                is BrowseTarget.Search -> credit != null || asked?.matches(card.subject()) == true
            }
            if (belongs) BrowseTitle(card, credit?.role) else null
        }.sortedWith(compareByDescending<BrowseTitle> { it.card.year ?: 0 }.thenBy { it.card.name })
        val owned: Set<Pair<TitleKind, Int?>> = titles.mapTo(mutableSetOf()) { it.kind to it.tmdbId }
        val elsewhere = credits.filter { (it.kind to it.tmdbId) !in owned }
        fun BrowseTitle.subject() = card.subject(downloaded = (badges[card.titleId] ?: DownloadBadge.None) != DownloadBadge.None)
        return Lists(
            library = here.filter { filter.matches(it.subject()) },
            online = elsewhere.filter { filter.matches(it.subject()) },
            subjects = here.map { it.subject() } + elsewhere.map { it.subject() },
        )
    }

    public companion object {
        public fun factory(
            library: LibraryRepository,
            target: BrowseTarget,
            downloads: StateFlow<Map<Int, DownloadBadge>>,
            kept: KeptFilters,
        ): ViewModelProvider.Factory = viewModelFactory {
            initializer { BrowseViewModel(library, target, downloads, kept) }
        }
    }
}
