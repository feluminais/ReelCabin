package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.RatingSource
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.net.TitleDetailsView
import kotlinx.coroutines.Job
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import java.time.LocalDate
import java.time.ZoneOffset

public class RatedSeason(public val season: SeasonView, public val episodes: List<RatedEpisode>)

/**
 * [seasons] are those on the page. [choices] are what a long show offers to pick from, with [season] the one picked,
 * and are empty for a show that fits on the page whole. [filledFrom] is the source of the ratings that fill gaps, null
 * while none does. [canPickSource]: both sources rated something. [failedTitle]: the title itself couldn't be read.
 */
public data class EpisodeRatingsState(
    val name: String = "",
    val seasons: List<RatedSeason> = emptyList(),
    val choices: List<SeasonView> = emptyList(),
    val season: Int? = null,
    val from: RatingsFrom = RatingsFrom.Auto,
    val canPickSource: Boolean = false,
    val filledFrom: RatingSource? = null,
    val progress: RatingsProgress = RatingsProgress.Reading,
    val failedTitle: Boolean = false,
)

public sealed interface RatingsProgress {
    /** The title is being read. Nothing is listed yet. */
    public data object Reading : RatingsProgress

    public data class Loading(val season: Int, val of: Int) : RatingsProgress

    /** [failed] seasons gave no answer, and [partial] tells that one came without some of its ratings. */
    public data class Done(val failed: Int = 0, val partial: Boolean = false, val none: Boolean = false) : RatingsProgress {
        val canRetry: Boolean get() = failed > 0 || partial
    }
}

/**
 * How every episode of a show is rated. The seasons are asked for one after another while the page is in view: each is
 * a request on the sharing PC's own key. A long show shows, and asks for, one season at a time.
 *
 * @param startSeason the season a long show opens on, when it is one of its own.
 */
public class EpisodeRatingsViewModel(
    private val library: LibraryRepository,
    private val titleId: Int,
    private val startSeason: Int = 0,
    private val today: () -> LocalDate = { LocalDate.now(ZoneOffset.UTC) },
) : ViewModel() {
    private val _state = MutableStateFlow(EpisodeRatingsState())
    public val state: StateFlow<EpisodeRatingsState> = _state.asStateFlow()

    private var title: TitleDetailsView? = null
    private val answers = mutableMapOf<Int, SeasonAnswer>()
    private var from = RatingsFrom.Auto
    private var picked: Int? = null
    private var progress: RatingsProgress = RatingsProgress.Reading
    private var loading: Job? = null

    // The specials aren't part of it.
    private val seasons: List<SeasonView>
        get() = title?.seasons.orEmpty().filter { it.number > 0 && it.episodes.isNotEmpty() }.sortedBy { it.number }

    private val wanted: List<SeasonView>
        get() = picked?.let { number -> seasons.filter { it.number == number } } ?: seasons

    /** The page came into view: what isn't here yet is asked for. */
    public fun onShown() {
        if (loading?.isActive != true) load()
    }

    /** Out of view: nothing more is asked for. */
    public fun onHidden() {
        loading?.cancel()
    }

    public fun onRetry() {
        answers.entries.removeAll { it.value.failed || it.value.details?.ratingsIssue != null }
        load()
    }

    public fun onSourcePicked(source: RatingsFrom) {
        from = source
        show()
    }

    public fun onSeasonPicked(number: Int) {
        if (picked == number) return
        picked = number
        load()
    }

    private fun load() {
        loading?.cancel()
        loading = viewModelScope.launch {
            val show = title ?: read() ?: return@launch
            val shown = wanted
            val asking = shown.filter { it.number !in answers }
            asking.forEachIndexed { index, season ->
                progress = RatingsProgress.Loading(shown.size - asking.size + index + 1, shown.size)
                show()
                val answer = library.seasonRatings(checkNotNull(show.tmdbId), season.number)
                answers[season.number] = SeasonAnswer((answer as? Outcome.Ok)?.value, failed = answer is Outcome.Err)
            }
            val got = shown.mapNotNull { answers[it.number] }
            progress = RatingsProgress.Done(
                failed = got.count { it.failed },
                partial = got.any { it.details?.ratingsIssue != null },
                none = got.none { answer -> answer.details?.episodes.orEmpty().any { it.imdbRating != null || it.tmdbRating != null } },
            )
            show()
        }
    }

    private suspend fun read(): TitleDetailsView? {
        _state.value = EpisodeRatingsState()
        val read = (library.title(titleId) as? Outcome.Ok)?.value?.takeIf { it.tmdbId != null }
        if (read == null) {
            _state.value = EpisodeRatingsState(progress = RatingsProgress.Done(), failedTitle = true)
            return null
        }
        title = read
        val all = seasons
        if (isLong(all)) picked = (all.firstOrNull { it.number == startSeason } ?: all.first()).number
        return read
    }

    private fun show() {
        val show = title ?: return
        val got = answers.values.mapNotNull { it.details }
        val lead = leadOf(got)
        val rated = got.flatMap { it.episodes }
        val listed = wanted.map { RatedSeason(it, ratedEpisodes(it, answers[it.number], from, lead, today())) }
        val fills = listed.any { season -> season.episodes.any { it.filled } }
        _state.value = EpisodeRatingsState(
            name = show.name,
            seasons = listed,
            choices = if (picked != null) seasons else emptyList(),
            season = picked,
            from = from,
            canPickSource = rated.any { it.imdbRating != null } && rated.any { it.tmdbRating != null },
            filledFrom = if (fills) otherThan(lead) else null,
            progress = progress,
        )
    }

    // Keep in step with UpdateSeasonChoices in EpisodeGraphViewModel.cs.
    private fun isLong(all: List<SeasonView>) = all.size > 1 &&
        (all.size > LONG_SEASONS || all.sumOf { it.episodes.size } > LONG_SHOW || all.any { it.episodes.size > LONG_SEASON })

    private fun otherThan(source: RatingSource?) = if (source == RatingSource.Imdb) RatingSource.Tmdb else RatingSource.Imdb

    public companion object {
        private const val LONG_SEASONS = 10
        private const val LONG_SHOW = 120
        private const val LONG_SEASON = 30

        public fun factory(library: LibraryRepository, titleId: Int, startSeason: Int): ViewModelProvider.Factory = viewModelFactory {
            initializer { EpisodeRatingsViewModel(library, titleId, startSeason) }
        }
    }
}
