package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.KeptPlaces
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.CollectionLook
import io.github.feluminais.reelcabin.net.CollectionLookRequest
import io.github.feluminais.reelcabin.net.CollectionOrderRequest
import io.github.feluminais.reelcabin.net.CollectionTitlesRequest
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.ContinueItem
import io.github.feluminais.reelcabin.net.CreateCollectionRequest
import io.github.feluminais.reelcabin.net.ExtraReply
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.net.MediaInfoReply
import io.github.feluminais.reelcabin.net.NextReply
import io.github.feluminais.reelcabin.net.OpenQualityReply
import io.github.feluminais.reelcabin.net.OpenQualityRequest
import io.github.feluminais.reelcabin.net.PersonCredits
import io.github.feluminais.reelcabin.net.PersonDetails
import io.github.feluminais.reelcabin.net.RenameCollectionRequest
import io.github.feluminais.reelcabin.net.SavedPlaces
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.SeasonDetails
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleDetails
import io.github.feluminais.reelcabin.net.TitleDetailsView
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.UpcomingEpisode
import io.github.feluminais.reelcabin.net.WatchedRequest
import io.github.feluminais.reelcabin.net.WatchlistEntry
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.filter
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.coroutines.withTimeoutOrNull
import java.net.URLEncoder
import java.time.LocalDate
import java.util.Locale
import kotlin.time.Duration.Companion.seconds
import io.github.feluminais.reelcabin.net.SearchResults as ServerSearchResults

/** The two lists of the library. */
public enum class MediaKind(public val wire: TitleKind) {
    Movie(TitleKind.Movie),
    Show(TitleKind.Show),
}

/** A title the search found in the library. */
public data class SearchHit(
    val titleId: Int,
    val kind: TitleKind,
    val name: String,
    val year: Int?,
    val posterPath: String?,
)

/**
 * The library of the server this phone joined. Every call goes over the network when reachable. A failure comes back
 * as an [Outcome.Err] and is told to the [monitor], which shows the states that hold.
 *
 * A read that finds the server out of reach gives the last answer kept in [cache] (persisted on disk across restarts)
 * or [savedTitle] (kept beside downloaded files), so Home, Movies, Shows, Search, collections and title pages
 * stay usable while offline. Each place the server gives or takes is told to [places], so a downloaded file starts there offline too.
 *
 * Keep in step with RemoteLibrary.cs: the routes and what a missing title reads as.
 *
 * @param scope listens to the [monitor] for as long as the session lasts.
 * @param onReconnected runs once the connection returns after a drop, before [changed] is emitted (e.g. to flush
 *   pending progress first so pages reload the merged server state).
 */
public class LibraryRepository(
    private val api: Api,
    private val monitor: ConnectionMonitor,
    scope: CoroutineScope,
    private val places: KeptPlaces = KeptPlaces.None,
    public val cache: LibraryCache = LibraryCache(),
    private val savedTitle: (Int) -> TitleDetailsView? = { null },
    private val onReconnected: (suspend () -> Unit)? = null,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) {
    // Only that something changed matters, and one signal covers any number of changes.
    private val _changed = MutableSharedFlow<Unit>(extraBufferCapacity = 1, onBufferOverflow = BufferOverflow.DROP_OLDEST)

    /** The library changed on the server, or the connection came back after missing whatever changed meanwhile. */
    public val changed: SharedFlow<Unit> = _changed.asSharedFlow()

    // How many players are open. Two overlap while one episode hands over to the next.
    private val players = MutableStateFlow(0)

    init {
        scope.launch {
            // The place saved every 10 s of playing comes back as a change. No page shows while a player covers them.
            monitor.events.filter { it.name == LIBRARY_CHANGED }.collectLatest {
                awaitNoPlayer()
                _changed.tryEmit(Unit)
            }
        }
        scope.launch {
            var down = false
            var connected = false
            monitor.state.collect { state ->
                when {
                    state == ConnectionState.Connected -> {
                        if (down) {
                            onReconnected?.invoke()
                            _changed.tryEmit(Unit)
                        }
                        down = false
                        connected = true
                    }
                    // A first try passes through Connecting, which says nothing about what was missed. A dropped
                    // connection that tries again at once goes back to it, and whatever changed meanwhile was missed.
                    state != ConnectionState.Connecting || connected -> {
                        down = true
                        connected = false
                    }
                }
            }
        }
    }

    /** The server answered last time it was asked. A call now likely gets through. */
    public val connected: Boolean
        get() = monitor.state.value == ConnectionState.Connected

    /** The server couldn't be reached last time. What the phone keeps is all there is for now. */
    public val unreachable: Boolean
        get() = monitor.state.value == ConnectionState.Unreachable

    /** A player covers the pages, so changes wait. Every call needs one of [playerClosed]. */
    public fun playerOpened() {
        players.update { it + 1 }
    }

    public fun playerClosed() {
        players.update { it - 1 }
    }

    /** Returns once no player covers the pages. */
    public suspend fun awaitNoPlayer() {
        players.first { it == 0 }
    }

    /** Tells every open screen to reload from the server (or cache). */
    public fun notifyChanged() {
        _changed.tryEmit(Unit)
    }

    public suspend fun cachedContinue(): List<ContinueItem>? = cache.continueWatching.read()?.items

    public suspend fun cachedRecent(): List<TitleCard>? = cache.recent.read()?.items

    public suspend fun cachedUpcoming(): List<UpcomingEpisode>? = cache.upcoming.read()?.items

    public suspend fun cachedTitles(kind: MediaKind): List<TitleCard>? = cache.titles(kind).read()?.items

    public suspend fun cachedCollections(): List<CollectionView>? = cache.collections.read()?.items

    public suspend fun cachedSaved(): List<WatchlistEntry>? = cache.saved.read()?.items

    public suspend fun cachedTitle(id: Int): TitleDetailsView? =
        cache.title(id) ?: withContext(io) { savedTitle(id) }

    public suspend fun continueWatching(): Outcome<List<ContinueItem>> =
        list(cache.continueWatching, "continue?limit=$ROW_LIMIT")

    public suspend fun recent(): Outcome<List<TitleCard>> =
        list(cache.recent, "recent?limit=$ROW_LIMIT")

    /** The next episode of each show that has one out on [from] or in the two weeks after. None when the server is too old to tell. */
    public suspend fun upcoming(from: LocalDate): Outcome<List<UpcomingEpisode>> {
        val outcome = list(cache.upcoming, "upcoming?limit=$ROW_LIMIT&from=$from")
        return if (outcome.isNotFound()) Outcome.Ok(emptyList()) else outcome
    }

    /** In the server's order, by name. */
    public suspend fun titles(kind: MediaKind): Outcome<List<TitleCard>> =
        list(cache.titles(kind), "titles?kind=${kind.wire.name}")

    /** Null when the title is no longer shared with this account. */
    public suspend fun title(id: Int): Outcome<TitleDetailsView?> {
        val outcome = kept(
            read = { cachedTitle(id) },
            write = { details ->
                cache.saveTitle(details)
                places.rememberTitle(details)
            },
        ) {
            api.get<TitleDetailsView>("titles/$id")
        }
        if (!outcome.isNotFound()) return outcome
        cache.forgetTitle(id)
        return Outcome.Ok(null)
    }

    /** Re-reads each title from the server into the cache and downloads folder, ignoring ones that fail. */
    public suspend fun refreshTitles(ids: Collection<Int>) {
        for (id in ids.distinct()) {
            val outcome = told(apiCall { api.get<TitleDetailsView>("titles/$id") })
            if (outcome is Outcome.Ok) {
                cache.saveTitle(outcome.value)
                places.rememberTitle(outcome.value)
            }
        }
    }

    /** Titles in the library whose name matches [text]. Blank text matches nothing and asks nothing. */
    public suspend fun search(text: String): Outcome<List<SearchHit>> {
        val query = text.trim()
        if (query.isEmpty()) return Outcome.Ok(emptyList())
        if (monitor.state.value == ConnectionState.Unreachable) {
            cachedSearch(query)?.let { return Outcome.Ok(it) }
        }
        val route = "search/local?q=${query.encoded()}&limit=$SEARCH_LIMIT"
        val outcome = told(apiCall { api.get<List<TitleCard>>(route) }.map { cards -> cards.map(::hitOf) })
        if (outcome is Outcome.Err && outcome.error is AppError.Unreachable) {
            cachedSearch(query)?.let { return Outcome.Ok(it) }
        }
        return outcome
    }

    /** Every title of both lists: as last kept, or read now when one was never kept. Empty when neither can be read. */
    public suspend fun allTitles(): List<TitleCard> =
        MediaKind.entries.flatMap { kind -> cachedTitles(kind) ?: (titles(kind) as? Outcome.Ok)?.value.orEmpty() }

    /** The library, people, genres and online titles that match [text], as the PC's search finds them. */
    public suspend fun searchOnline(text: String): Outcome<ServerSearchResults> =
        online("search?q=${text.trim().encoded()}") { api.get(it) }

    /** Who a person is. [id] is TMDB's. */
    public suspend fun person(id: Int): Outcome<PersonDetails> = online("search/people/$id/details") { api.get(it) }

    /** What a person acted in and directed. [id] is TMDB's. */
    public suspend fun personCredits(id: Int): Outcome<PersonCredits> = online("search/people/$id") { api.get(it) }

    /** TMDB's titles for the text, genre, director and years of [filter]. [directorId] is TMDB's, 0 when unknown. */
    public suspend fun discover(filter: TitleFilter, directorId: Int = 0): Outcome<List<SearchCandidate>> {
        val query = listOfNotNull(
            filter.text?.let { "text=${it.encoded()}" },
            filter.genre?.let { "genre=${it.encoded()}" },
            filter.director?.let { "director=${it.encoded()}&directing=true" },
            directorId.takeIf { it > 0 }?.let { "personId=$it" },
            filter.yearFrom?.let { "yearFrom=$it" },
            filter.yearTo?.let { "yearTo=$it" },
        )
        return online("search/discover?${query.joinToString("&")}") { api.get(it) }
    }

    /** A title as its source describes it, with everyone in its cast. [tmdbId] as the library has it. */
    public suspend fun titleWithCast(tmdbId: Int, kind: TitleKind): Outcome<TitleDetails> =
        online("online/${if (kind == TitleKind.Show) "tv" else "movie"}/$tmdbId?cast=true") { api.get(it) }

    /** The library titles most like one, best first. None when the server is too old to find them, or the title is gone. */
    public suspend fun similar(titleId: Int): Outcome<List<TitleCard>> {
        val outcome = online<List<TitleCard>>("titles/$titleId/similar?limit=$ROW_LIMIT") { api.get(it) }
        return if (outcome.isNotFound()) Outcome.Ok(emptyList()) else outcome
    }

    /** A season's episodes with their ratings. [tmdbId] is the show's, as the library has it. */
    public suspend fun seasonRatings(tmdbId: Int, season: Int): Outcome<SeasonDetails> =
        online("online/tv/$tmdbId/seasons/$season") { api.get(it) }

    /** What is in a file. Null when the server is too old to tell, or the file is no longer shared with this account. */
    public suspend fun mediaInfo(fileId: Int): Outcome<MediaInfoReply?> {
        val outcome = online<MediaInfoReply>("files/$fileId/media-info") { api.get(it) }
        return if (outcome.isNotFound()) Outcome.Ok(null) else outcome
    }

    /** Has the server play a file at a lower quality. The playback stays open until the proxy that relays it closes it. */
    public suspend fun openQuality(fileId: Int, request: OpenQualityRequest): Outcome<OpenQualityReply> =
        told(apiCall { api.send("POST", "files/$fileId/quality", request) })

    /** Forgets that the title was watched and where it stopped. */
    public suspend fun resetProgress(titleId: Int): Outcome<Unit> {
        val outcome = told(apiCall { api.send<Unit>("DELETE", "titles/$titleId/progress") })
        if (outcome is Outcome.Ok) {
            refreshTitles(listOf(titleId))
            notifyChanged()
        }
        return outcome
    }

    /** Takes the title off Continue watching until it is played again, or with [dismissed] false puts it back. */
    public suspend fun setContinueDismissed(titleId: Int, dismissed: Boolean): Outcome<Unit> = setDismissed("continue", titleId, dismissed)

    /** Takes the title off Recently added until a new file of it is added, or with [dismissed] false puts it back. */
    public suspend fun setRecentDismissed(titleId: Int, dismissed: Boolean): Outcome<Unit> = setDismissed("recent", titleId, dismissed)

    private suspend fun setDismissed(list: String, titleId: Int, dismissed: Boolean): Outcome<Unit> {
        val outcome = told(apiCall { api.send<Unit>(if (dismissed) "POST" else "DELETE", "$list/$titleId/dismiss") })
        if (outcome is Outcome.Ok) notifyChanged()
        return outcome
    }

    /** The account's collections with their titles, in their order. Null when the server is too old to give them. */
    public suspend fun collections(): Outcome<List<CollectionView>?> {
        val outcome = list(cache.collections, "collections")
        return if (outcome.isNotFound()) Outcome.Ok(null) else outcome
    }

    public suspend fun createCollection(name: String, titleIds: List<Int>): Outcome<Unit> =
        told(apiCall { api.send<Unit>("POST", "collections", CreateCollectionRequest(name, titleIds)) })

    // Each of the edits below names the revision of the collection the viewer saw, and is refused with CollectionChanged
    // when another device changed the collection since in a way the edit can't be joined with (CollectionStore.cs).

    public suspend fun renameCollection(collection: CollectionView, name: String): Outcome<Unit> =
        told(apiCall { api.send<Unit>("PUT", "collections/${collection.id}", RenameCollectionRequest(name, collection.revision)) })

    public suspend fun deleteCollection(collection: CollectionView): Outcome<Unit> =
        told(apiCall { api.send<Unit>("DELETE", "collections/${collection.id}?revision=${collection.revision}") })

    public suspend fun addToCollection(collection: CollectionView, titleId: Int): Outcome<Unit> =
        told(apiCall { api.send<Unit>("POST", "collections/${collection.id}/titles", titleOf(collection, titleId)) })

    public suspend fun removeFromCollection(collection: CollectionView, titleId: Int): Outcome<Unit> =
        told(apiCall { api.send<Unit>("POST", "collections/${collection.id}/titles/remove", titleOf(collection, titleId)) })

    // The order and the folder's color have no revision to name: the last ones sent stay.

    public suspend fun reorderCollections(ids: List<Int>): Outcome<Unit> =
        told(apiCall { api.send<Unit>("PUT", "collections/order", CollectionOrderRequest(ids)) })

    public suspend fun reorderCollection(id: Int, titleIds: List<Int>): Outcome<Unit> =
        told(apiCall { api.send<Unit>("PUT", "collections/$id/order", CollectionOrderRequest(titleIds)) })

    /** [color] as in [CollectionLook]. NotFound also when the server is older than this route. */
    public suspend fun setCollectionColor(id: Int, color: String?): Outcome<Unit> =
        told(apiCall { api.send<Unit>("PUT", "collections/$id/look", CollectionLookRequest(color)) })

    /** The titles the account saved, newest first. Null when the server is too old to keep any for a phone. */
    public suspend fun saved(): Outcome<List<WatchlistEntry>?> {
        val outcome = list(cache.saved, "saved")
        return if (outcome.isNotFound()) Outcome.Ok(null) else outcome
    }

    /** Saves a title, or with [places] puts one back as it was before it was taken off the list. */
    public suspend fun save(title: TitleKey, places: SavedPlaces = SavedPlaces()): Outcome<Unit> =
        told(apiCall { api.send<Unit>("PUT", title.savedRoute, places) })

    public suspend fun unsave(title: TitleKey): Outcome<SavedPlaces> =
        told(apiCall { api.send<SavedPlaces>("DELETE", title.savedRoute) })

    private val TitleKey.savedRoute: String
        get() = "saved/${if (kind == TitleKind.Movie) "movie" else "tv"}/$tmdbId"

    private fun titleOf(collection: CollectionView, titleId: Int) = CollectionTitlesRequest(listOf(titleId), collection.revision)

    // A question only the server can answer. Out of reach, it isn't asked: the page has shown what the phone keeps.
    private suspend fun <T> online(route: String, call: suspend (String) -> T): Outcome<T> {
        if (monitor.state.value == ConnectionState.Unreachable) return Outcome.Err(AppError.Unreachable())
        return told(apiCall { call(route) })
    }

    /** The file of the episode to play next, or null when there is none or the title is gone. */
    public suspend fun next(titleId: Int): Outcome<Int?> {
        if (monitor.state.value == ConnectionState.Unreachable) {
            return Outcome.Err(AppError.Unreachable(nothingListens = false))
        }
        val outcome = told(apiCall { api.get<NextReply>("titles/$titleId/next") })
        return if (outcome.isNotFound()) Outcome.Ok(null) else outcome.map { it.fileId }
    }

    /** A file's name, length and saved progress. Null when it is no longer shared with this account. */
    public suspend fun file(fileId: Int): Outcome<FileReply?> {
        val outcome = told(apiCall { api.get<FileReply>("files/$fileId") })
        val saved = (outcome as? Outcome.Ok)?.value?.saved
        if (saved != null) places.rememberPlace(fileId, saved.positionS, saved.durationS, saved.watched)
        return if (outcome.isNotFound()) Outcome.Ok(null) else outcome
    }

    /**
     * What the server says of a downloaded file, or null when it can't say soon. The film plays without it, and a
     * connection that was just lost still counts as one until a request on it gives up, which takes far longer.
     */
    public suspend fun fileOfDownload(fileId: Int): FileReply? {
        if (!connected) return null
        return withContext(io) { withTimeoutOrNull(DOWNLOAD_ANSWER_LIMIT) { (file(fileId) as? Outcome.Ok)?.value } }
    }

    /** The subtitle and audio files beside a video, by their number on the server. */
    public suspend fun extras(fileId: Int): Outcome<List<ExtraReply>> =
        told(apiCall { api.get<List<ExtraReply>>("files/$fileId/extras") })

    /** No [changed] follows: the page that marks reads the title again itself. */
    public suspend fun setWatched(fileId: Int, watched: Boolean): Outcome<Unit> {
        val outcome = told(apiCall { api.send<Unit>("PUT", "files/$fileId/watched", WatchedRequest(watched)) })
        if (outcome is Outcome.Ok) places.rememberPlace(fileId, null, 0.0, watched)
        return outcome
    }

    private suspend fun cachedSearch(query: String): List<SearchHit>? {
        val movies = cachedTitles(MediaKind.Movie)
        val shows = cachedTitles(MediaKind.Show)
        if (movies == null && shows == null) return null
        val needle = query.lowercase(Locale.ROOT)
        return (movies.orEmpty() + shows.orEmpty())
            .filter { it.name.lowercase(Locale.ROOT).contains(needle) }
            .sortedWith(compareBy<TitleCard>({ !it.name.lowercase(Locale.ROOT).startsWith(needle) }, { it.name.lowercase(Locale.ROOT) }))
            .take(SEARCH_LIMIT)
            .map(::hitOf)
    }

    // The server sends a list only when it isn't the kept one.
    private suspend fun <T> list(kept: LibraryCache.KeptList<T>, route: String): Outcome<List<T>> {
        val last = kept.read()
        return kept(read = { last?.items }) {
            val newer = api.getNewer(route, kept.serializer, last?.tag)
            if (newer != null) kept.write(newer)
            newer?.value ?: checkNotNull(last).items
        }
    }

    private suspend fun <T> kept(
        read: suspend () -> T?,
        write: suspend (T) -> Unit = {},
        call: suspend () -> T,
    ): Outcome<T> {
        if (monitor.state.value == ConnectionState.Unreachable) {
            read()?.let { return Outcome.Ok(it) }
        }
        return when (val outcome = told(apiCall { call() })) {
            is Outcome.Ok -> outcome.also { write(it.value) }
            is Outcome.Err -> read()?.takeIf { outcome.error is AppError.Unreachable }?.let { Outcome.Ok(it) } ?: outcome
        }
    }

    private fun <T> told(outcome: Outcome<T>): Outcome<T> {
        if (outcome is Outcome.Err) monitor.report(outcome.error)
        return outcome
    }

    private companion object {
        const val LIBRARY_CHANGED = "library-changed"
        val DOWNLOAD_ANSWER_LIMIT = 2.seconds

        // As many as a row on Home shows. Keep in step with RowLimit in PageViewModels.cs, so both ends show the same rows.
        const val ROW_LIMIT = 20
        const val SEARCH_LIMIT = 50
    }
}

private fun Outcome<*>.isNotFound(): Boolean = ((this as? Outcome.Err)?.error as? AppError.Api)?.code == ApiErrorCode.NotFound

private fun String.encoded(): String = URLEncoder.encode(this, Charsets.UTF_8.name())

private fun <T, R> Outcome<T>.map(transform: (T) -> R): Outcome<R> = when (this) {
    is Outcome.Ok -> Outcome.Ok(transform(value))
    is Outcome.Err -> this
}

private fun hitOf(card: TitleCard): SearchHit = SearchHit(card.titleId, card.kind, card.name, card.year, card.posterPath)
