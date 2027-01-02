package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ContinueItem
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.UpcomingEpisode
import io.github.feluminais.reelcabin.player.PendingProgress
import kotlinx.coroutines.Job
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import java.time.LocalDate

/** [failed]: nothing could be read yet. Once something has been, a failure leaves it on screen. */
public data class HomeState(
    val continueWatching: List<ContinueItem> = emptyList(),
    val recent: List<TitleCard> = emptyList(),
    val upcoming: List<UpcomingShow> = emptyList(),
    val loading: Boolean = true,
    val failed: Boolean = false,
) {
    /** Read, and nothing is shared with this account. */
    val isEmpty: Boolean
        get() = !loading && !failed && !hasTitles

    val hasTitles: Boolean
        get() = continueWatching.isNotEmpty() || recent.isNotEmpty() || upcoming.isNotEmpty()
}

/**
 * Home: Continue watching, Recently added and Upcoming, read again whenever the library changes, the page comes back into
 * view, or the server takes progress [waiting] to be sent, as when the player over the page closed.
 *
 * @param today the day on this phone, which "Today" in Upcoming means. The server may be in another time zone.
 */
public class HomeViewModel(
    private val library: LibraryRepository,
    private val waiting: StateFlow<Map<Int, PendingProgress>> = MutableStateFlow(emptyMap()),
    private val today: () -> LocalDate = { LocalDate.now() },
) : ViewModel() {
    private val _state = MutableStateFlow(HomeState())
    public val state: StateFlow<HomeState> = _state.asStateFlow()

    private var loading: Job? = null
    private var read = false
    private var shownBefore = false
    private var loadedContinue: List<ContinueItem> = emptyList()
    private var loadedUpcoming: List<UpcomingEpisode> = emptyList()

    init {
        load()
        viewModelScope.launch { library.changed.whileShown(_state).collect { load() } }
        viewModelScope.launch {
            var before = waiting.value
            waiting.collect { now ->
                showContinue()
                // The server has a file's progress now: its rows read it. The server says so too, but only seconds later.
                if ((before.keys - now.keys).isNotEmpty()) load()
                before = now
            }
        }
    }

    /** The page came into view, as when the player over it closed, or a new day began under it. The first time, it is already loading. */
    public fun onShown() {
        if (shownBefore) load()
        shownBefore = true
    }

    public fun onRetry() {
        load()
    }

    private fun load() {
        loading?.cancel()
        loading = viewModelScope.launch {
            if (!read) {
                val cachedContinue = library.cachedContinue()
                val cachedRecent = library.cachedRecent()
                loadedUpcoming = library.cachedUpcoming().orEmpty()
                if (cachedContinue != null || cachedRecent != null) {
                    read = true
                    if (cachedContinue != null) loadedContinue = cachedContinue
                    _state.update {
                        it.copy(
                            continueWatching = loadedContinue.withWaiting(waiting.value),
                            recent = cachedRecent ?: it.recent,
                            upcoming = loadedUpcoming.asOf(today()),
                            loading = false,
                            failed = false,
                        )
                    }
                }
            }
            val continuing = async { library.continueWatching() }
            val coming = async { library.upcoming(today()) }
            val recent = library.recent()
            val playing = continuing.await()
            (coming.await() as? Outcome.Ok)?.value?.let { loadedUpcoming = it }
            read = read || playing is Outcome.Ok || recent is Outcome.Ok
            (playing as? Outcome.Ok)?.value?.let { loadedContinue = it }
            _state.update {
                it.copy(
                    continueWatching = loadedContinue.withWaiting(waiting.value),
                    recent = (recent as? Outcome.Ok)?.value ?: it.recent,
                    upcoming = loadedUpcoming.asOf(today()),
                    loading = false,
                    failed = !read,
                )
            }
        }
    }

    private fun showContinue() {
        if (loadedContinue.isEmpty()) return
        _state.update { it.copy(continueWatching = loadedContinue.withWaiting(waiting.value)) }
    }

    public companion object {
        public fun factory(library: LibraryRepository, waiting: StateFlow<Map<Int, PendingProgress>>): ViewModelProvider.Factory =
            viewModelFactory {
                initializer { HomeViewModel(library, waiting) }
            }
    }
}

private fun List<ContinueItem>.withWaiting(waiting: Map<Int, PendingProgress>): List<ContinueItem> {
    if (waiting.isEmpty()) return this
    return map { item ->
        val entry = waiting[item.fileId] ?: return@map item
        item.copy(
            positionS = entry.positionS ?: item.positionS,
            durationS = entry.durationS.takeIf { it > 0 } ?: item.durationS,
        )
    }
}
