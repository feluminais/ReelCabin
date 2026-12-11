package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.PersonDetails
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleKind
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch

/** What a browse page is about. */
public sealed interface BrowseTarget {
    /** [id] is TMDB's, or 0 or less for a person known only by name. */
    public data class Person(val id: Int, val name: String) : BrowseTarget

    public data class Genre(val name: String) : BrowseTarget
}

/** A library title on a browse page, with the part its person had in it when that is known. */
public data class BrowseTitle(val card: TitleCard, val role: String? = null)

/**
 * [library]: the titles the library has, newest first. [online]: the ones it doesn't, most voted first, empty while
 * [lookingOnline] and when the server couldn't say, [onlineFailed]. [person] is who the page is about, once known.
 */
public data class BrowseState(
    val library: List<BrowseTitle> = emptyList(),
    val online: List<SearchCandidate> = emptyList(),
    val person: PersonDetails? = null,
    val loading: Boolean = true,
    val lookingOnline: Boolean = true,
    val onlineFailed: Boolean = false,
) {
    val isEmpty: Boolean
        get() = !loading && !lookingOnline && !onlineFailed && library.isEmpty() && online.isEmpty()
}

/**
 * A person's page or a genre's: the library titles they are in, from what the phone keeps, and the titles the library
 * doesn't have, from the server's search.
 */
public class BrowseViewModel(private val library: LibraryRepository, public val target: BrowseTarget) : ViewModel() {
    private val _state = MutableStateFlow(BrowseState())
    public val state: StateFlow<BrowseState> = _state.asStateFlow()

    private var titles: List<TitleCard> = emptyList()
    private var credits: List<SearchCandidate> = emptyList()
    private var asking: Job? = null

    init {
        viewModelScope.launch { readLibrary() }
        viewModelScope.launch { library.changed.collect { readLibrary() } }
        askOnline()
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
            show { it.copy(lookingOnline = false) }
            return
        }
        asking?.cancel()
        asking = viewModelScope.launch {
            show { it.copy(lookingOnline = true, onlineFailed = false) }
            val outcome = when (target) {
                is BrowseTarget.Genre -> library.onlineOfGenre(target.name)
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

    /** Applies [change] with the two lists worked out again from what is known now. */
    private fun show(change: (BrowseState) -> BrowseState) {
        val byId = credits.associateBy { it.kind to it.tmdbId }
        val here = titles.mapNotNull { card ->
            val credit = card.tmdbId?.let { byId[card.kind to it] }
            val belongs = when (target) {
                is BrowseTarget.Genre -> card.hasGenre(target.name)
                is BrowseTarget.Person -> credit != null || card.credits(target.id, target.name)
            }
            if (belongs) BrowseTitle(card, credit?.role) else null
        }.sortedWith(compareByDescending<BrowseTitle> { it.card.year ?: 0 }.thenBy { it.card.name })
        val owned: Set<Pair<TitleKind, Int?>> = titles.mapTo(mutableSetOf()) { it.kind to it.tmdbId }
        val elsewhere = credits.filter { (it.kind to it.tmdbId) !in owned }
        _state.update { change(it).copy(library = here, online = elsewhere) }
    }

    public companion object {
        public fun factory(library: LibraryRepository, target: BrowseTarget): ViewModelProvider.Factory = viewModelFactory {
            initializer { BrowseViewModel(library, target) }
        }
    }
}
