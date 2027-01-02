package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext
import coil3.ImageLoader
import io.github.feluminais.reelcabin.library.SavedState
import io.github.feluminais.reelcabin.library.UpcomingShow
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.net.ContinueItem
import io.github.feluminais.reelcabin.net.EpisodeRow
import io.github.feluminais.reelcabin.net.SavedRef
import io.github.feluminais.reelcabin.net.SeasonView
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.WatchlistEntry
import java.time.LocalDate

// Sample library for the @Preview functions. No poster paths: a preview draws the plain tile, so it never waits on an
// image, and its screenshot stays the same from run to run.

/** A title name long enough to reach the end of any line it is on. */
internal const val PREVIEW_LONG_NAME = "The Assassination of Jesse James by the Coward Robert Ford: Extended Edition"

internal fun previewCard(id: Int, name: String, year: Int, kind: TitleKind = TitleKind.Movie): TitleCard = TitleCard(
    titleId = id,
    kind = kind,
    name = name,
    year = year,
    offline = false,
    hidden = false,
    missing = false,
    dateAdded = "2026-12-01T18:30:00Z",
)

internal val previewCards: List<TitleCard> = listOf(
    previewCard(1, "Heat", 1995),
    previewCard(2, "Dune", 2021),
    previewCard(3, "The Wire", 2002, TitleKind.Show),
    previewCard(4, "Arrival", 2016),
    previewCard(5, "Severance", 2022, TitleKind.Show),
    previewCard(6, "Collateral", 2004),
)

internal fun previewCollection(id: Int, name: String, titles: List<TitleCard>, saved: Int = 0, revision: Int = 1): CollectionView =
    CollectionView(id, name, titles, List(saved) { SavedRef(900 + it, TitleKind.Movie) }, revision = revision)

internal val previewCollections: List<CollectionView> = listOf(
    previewCollection(1, "Noir", previewCards, saved = 2),
    previewCollection(2, "Rainy days", previewCards.take(3)),
    previewCollection(3, PREVIEW_LONG_NAME, previewCards.take(1)),
    previewCollection(4, "For later", emptyList()),
)

internal fun previewSaved(id: Int, name: String, year: Int, rating: Double, libraryTitleId: Int? = null): WatchlistEntry = WatchlistEntry(
    tmdbId = id,
    kind = TitleKind.Movie,
    name = name,
    year = year,
    rating = rating,
    added = "2026-12-01T18:30:00Z",
    libraryTitleId = libraryTitleId,
    overview = "What $name is about.",
)

/** Newest first, as the server lists them. */
internal val previewSaved: List<WatchlistEntry> = listOf(
    previewSaved(901, "Sicario", 2015, 7.6),
    previewSaved(902, "Heat", 1995, 8.3, libraryTitleId = 1),
    previewSaved(903, PREVIEW_LONG_NAME, 2007, 7.5),
    previewSaved(904, "Blade Runner 2049", 2017, 8.0),
)

internal fun previewSavedTitles(state: SavedState, connected: Boolean = true): SavedTitles =
    SavedTitles(state, connected, onToggle = {}, onRemove = {})

internal fun previewContinue(id: Int, name: String, episode: String?, positionS: Double): ContinueItem = ContinueItem(
    titleId = id,
    fileId = id * 10,
    kind = if (episode == null) TitleKind.Movie else TitleKind.Show,
    titleName = name,
    episodeLabel = episode,
    positionS = positionS,
    durationS = 3_600.0,
    isNext = false,
    missing = false,
    lastPlayed = "2026-12-02T18:30:00Z",
)

internal fun previewUpcoming(id: Int, name: String, inDays: Int, episode: String = "S02E05"): UpcomingShow =
    UpcomingShow(previewCard(id, name, 2022, TitleKind.Show), episode, LocalDate.of(2026, 12, 2).plusDays(inDays.toLong()), inDays)

internal fun previewEpisode(
    season: Int,
    number: Int,
    name: String,
    watched: Boolean = false,
    positionS: Double = 0.0,
): EpisodeRow =
    EpisodeRow(
        episodeId = season * 100 + number,
        season = season,
        number = number,
        name = name,
        runtimeMin = 58,
        hidden = false,
        fileId = season * 100 + number,
        watched = watched,
        positionS = positionS,
        durationS = 3_480.0,
        missing = false,
    )

/** A show with two seasons: one watched, one started, and one to come in the first, the second not started. */
internal fun previewShow(
    name: String = "The Wire",
    episodeName: String = "The Detail",
): TitleDetailsView = TitleDetailsView(
    titleId = 3,
    kind = TitleKind.Show,
    name = name,
    tmdbId = 1438,
    year = 2002,
    endYear = 2008,
    overview = "Baltimore drug scene, seen through the eyes of drug dealers and law enforcement.",
    imdbRating = 9.3,
    offline = false,
    hidden = false,
    missing = false,
    seasons = listOf(
        SeasonView(
            id = 1,
            number = 1,
            name = "Season 1",
            hidden = false,
            episodes = listOf(
                previewEpisode(1, 1, "The Target", watched = true),
                previewEpisode(1, 2, episodeName, positionS = 1_390.0),
                previewEpisode(1, 3, "The Buys"),
            ),
        ),
        SeasonView(
            id = 2,
            number = 2,
            name = "Season 2",
            hidden = false,
            episodes = listOf(previewEpisode(2, 1, "Ebb Tide")),
        ),
    ),
    files = emptyList(),
)

/**
 * A loader without the app's poster fetcher: every poster stays the plain tile, and nothing is read from disk. The
 * previews and the screen tests draw with it.
 */
@Composable
internal fun previewImages(): ImageLoader {
    val context = LocalContext.current
    return remember(context) { ImageLoader(context) }
}
