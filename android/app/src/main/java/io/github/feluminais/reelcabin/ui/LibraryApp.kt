package io.github.feluminais.reelcabin.ui

import android.Manifest
import android.content.Intent
import android.os.Build
import androidx.activity.compose.rememberLauncherForActivityResult
import androidx.activity.result.contract.ActivityResultContracts
import androidx.compose.foundation.background
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Arrangement
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.Column
import androidx.compose.foundation.layout.Row
import androidx.compose.foundation.layout.WindowInsets
import androidx.compose.foundation.layout.consumeWindowInsets
import androidx.compose.foundation.layout.fillMaxWidth
import androidx.compose.foundation.layout.height
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.navigationBarsPadding
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.size
import androidx.compose.foundation.layout.width
import androidx.compose.foundation.selection.selectableGroup
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.Icon
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Scaffold
import androidx.compose.material3.SnackbarDuration
import androidx.compose.material3.SnackbarHost
import androidx.compose.material3.SnackbarHostState
import androidx.compose.material3.SnackbarResult
import androidx.compose.material3.Surface
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.CompositionLocalProvider
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.State
import androidx.compose.runtime.getValue
import androidx.compose.runtime.key
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.produceState
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.graphics.Color
import androidx.compose.ui.graphics.vector.ImageVector
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.platform.LocalResources
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.Role
import androidx.compose.ui.semantics.selected
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.text.font.FontWeight
import androidx.compose.ui.text.style.TextOverflow
import androidx.compose.ui.unit.dp
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.compose.LifecycleEventEffect
import androidx.lifecycle.compose.LifecycleResumeEffect
import androidx.lifecycle.compose.LifecycleStartEffect
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.collectAsStateWithLifecycle
import androidx.lifecycle.repeatOnLifecycle
import androidx.lifecycle.viewmodel.compose.LocalViewModelStoreOwner
import androidx.lifecycle.viewmodel.compose.viewModel
import androidx.navigation.NavDestination
import androidx.navigation.NavDestination.Companion.hasRoute
import androidx.navigation.NavGraph.Companion.findStartDestination
import androidx.navigation.NavGraphBuilder
import androidx.navigation.NavHostController
import androidx.navigation.compose.NavHost
import androidx.navigation.compose.composable
import androidx.navigation.compose.currentBackStackEntryAsState
import androidx.navigation.compose.rememberNavController
import androidx.navigation.toRoute
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadBadge
import io.github.feluminais.reelcabin.downloads.DownloadProblem
import io.github.feluminais.reelcabin.downloads.DownloadsEvent
import io.github.feluminais.reelcabin.downloads.DownloadsViewModel
import io.github.feluminais.reelcabin.external.ExternalPlaybackViewModel
import io.github.feluminais.reelcabin.external.ExternalPlayers
import io.github.feluminais.reelcabin.library.BrowseTarget
import io.github.feluminais.reelcabin.library.BrowseViewModel
import io.github.feluminais.reelcabin.library.CardEditsViewModel
import io.github.feluminais.reelcabin.library.CardEvent
import io.github.feluminais.reelcabin.library.CollectionsViewModel
import io.github.feluminais.reelcabin.library.ConnectionEvent
import io.github.feluminais.reelcabin.library.ConnectionViewModel
import io.github.feluminais.reelcabin.library.EpisodeRatingsViewModel
import io.github.feluminais.reelcabin.library.Frame
import io.github.feluminais.reelcabin.library.Gestures
import io.github.feluminais.reelcabin.library.GridViewModel
import io.github.feluminais.reelcabin.library.HomeViewModel
import io.github.feluminais.reelcabin.library.LibrarySession
import io.github.feluminais.reelcabin.library.Link
import io.github.feluminais.reelcabin.library.MediaKind
import io.github.feluminais.reelcabin.library.PlaybackSettingsActions
import io.github.feluminais.reelcabin.library.SavedState
import io.github.feluminais.reelcabin.library.SavedViewModel
import io.github.feluminais.reelcabin.library.SearchFilters
import io.github.feluminais.reelcabin.library.SearchViewModel
import io.github.feluminais.reelcabin.library.Sessions
import io.github.feluminais.reelcabin.library.SettingsEvent
import io.github.feluminais.reelcabin.library.SettingsViewModel
import io.github.feluminais.reelcabin.library.TitleEvent
import io.github.feluminais.reelcabin.library.TitleFileViewModel
import io.github.feluminais.reelcabin.library.TitleKey
import io.github.feluminais.reelcabin.library.TitleViewModel
import io.github.feluminais.reelcabin.library.untilTomorrow
import io.github.feluminais.reelcabin.net.CollectionView
import io.github.feluminais.reelcabin.party.PartyBarViewModel
import io.github.feluminais.reelcabin.party.PartyChatViewModel
import io.github.feluminais.reelcabin.party.PartyRoomRow
import io.github.feluminais.reelcabin.player.MpvPlayer
import io.github.feluminais.reelcabin.player.PlaybackTracks
import io.github.feluminais.reelcabin.player.PlayerViewModel
import io.github.feluminais.reelcabin.player.QualityChoices
import io.github.feluminais.reelcabin.player.QualitySettings
import io.github.feluminais.reelcabin.ui.downloads.DownloadQualitySheet
import io.github.feluminais.reelcabin.ui.downloads.problemText
import io.github.feluminais.reelcabin.ui.library.CardMenu
import io.github.feluminais.reelcabin.ui.library.CardTitle
import io.github.feluminais.reelcabin.ui.library.ConfirmDialog
import io.github.feluminais.reelcabin.ui.library.ConnectionStatus
import io.github.feluminais.reelcabin.ui.library.PageLoading
import io.github.feluminais.reelcabin.ui.library.WatchingStatus
import io.github.feluminais.reelcabin.ui.party.PartyBarView
import io.github.feluminais.reelcabin.ui.party.PartyEvents
import io.github.feluminais.reelcabin.ui.party.PartyInBackground
import io.github.feluminais.reelcabin.ui.party.PartyOpens
import io.github.feluminais.reelcabin.ui.player.PartyChatOverlay
import io.github.feluminais.reelcabin.ui.player.PartyOverlay
import io.github.feluminais.reelcabin.ui.theme.ReelCabinIcons
import io.github.feluminais.reelcabin.ui.theme.ReelCabinRule
import io.github.feluminais.reelcabin.ui.title.MediaInfoSheet
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import kotlinx.serialization.Serializable
import java.io.File

@Serializable internal data object HomeRoute

@Serializable internal data object MoviesRoute

@Serializable internal data object ShowsRoute

@Serializable internal data object DownloadsRoute

@Serializable internal data object SettingsRoute

@Serializable internal data object SearchRoute

@Serializable internal data class TitleRoute(val id: Int)

/** A person's page. [id] is TMDB's, 0 or less for one known only by name. */
@Serializable internal data class PersonRoute(val id: Int, val name: String)

@Serializable internal data class GenreRoute(val name: String)

/** What a search was narrowed to. No director is an empty name, and no years are zeros. */
@Serializable internal data class NarrowedRoute(val text: String, val director: String, val directorId: Int, val from: Int, val to: Int) {
    constructor(text: String, filters: SearchFilters) : this(
        text,
        filters.director?.name.orEmpty(),
        filters.director?.id ?: 0,
        filters.years?.first ?: 0,
        filters.years?.last ?: 0,
    )

    val target: BrowseTarget
        get() = BrowseTarget.Search(
            SearchFilters(
                director.takeIf { it.isNotEmpty() }?.let { SearchFilters.Director(it, directorId) },
                (from..to).takeIf { from > 0 },
            ),
            text,
        )
}

@Serializable internal data object SavedRoute

@Serializable internal data object CollectionsRoute

@Serializable internal data class CollectionRoute(val id: Int)

@Serializable internal data class AddTitlesRoute(val collectionId: Int)

/** [season] is the one the title's page lists, 0 for none. */
@Serializable internal data class RatingsRoute(val titleId: Int, val season: Int)

@Serializable internal data class PlayerRoute(val titleId: Int, val fileId: Int)

internal enum class Tab(val route: Any, val label: Int, val icon: () -> ImageVector) {
    Home(HomeRoute, R.string.tab_home, { ReelCabinIcons.Home }),
    Movies(MoviesRoute, R.string.tab_movies, { ReelCabinIcons.Movies }),
    Shows(ShowsRoute, R.string.tab_shows, { ReelCabinIcons.Shows }),
    Downloads(DownloadsRoute, R.string.tab_downloads, { ReelCabinIcons.Downloads }),
    Settings(SettingsRoute, R.string.tab_settings, { ReelCabinIcons.Settings }),
    ;

    companion object {
        fun of(destination: NavDestination?): Tab? = destination?.let { entries.firstOrNull { tab -> it.hasRoute(tab.route::class) } }
    }
}

/** What the pages need from the phone for downloads: when to ask for notifications, and how another player reads a file. */
public class DownloadAccess(public val notifications: () -> Boolean, public val contentUri: (File) -> String)

/**
 * The library of the server this phone has joined. [onLeave] runs once the phone has signed out, from Settings or a
 * screen that covers the pages, or finds it has no saved connection. Connect comes next. [shareLog] makes the share
 * Settings starts for its log, off the main thread, or null when it couldn't be made.
 */
@Composable
public fun LibraryApp(
    sessions: Sessions,
    access: DownloadAccess,
    onLeave: () -> Unit,
    modifier: Modifier = Modifier,
    shareLog: () -> Intent? = { null },
) {
    val opened by produceState<Opened?>(null, sessions) { value = Opened(sessions.current()) }
    val session = opened?.session
    when {
        opened == null -> PageLoading(modifier)
        session == null -> {
            val leave by rememberUpdatedState(onLeave)
            LaunchedEffect(opened) { leave() }
            PageLoading(modifier)
        }
        // The session owns the view models, so they end with it rather than with this screen.
        else -> key(session) {
            CompositionLocalProvider(LocalViewModelStoreOwner provides session) {
                SessionPages(session, access, onLeave, shareLog, modifier)
            }
        }
    }
}

private class Opened(val session: LibrarySession?)

@Composable
private fun SessionPages(
    session: LibrarySession,
    access: DownloadAccess,
    onLeave: () -> Unit,
    shareLog: () -> Intent?,
    modifier: Modifier = Modifier,
) {
    val connection: ConnectionViewModel = viewModel(factory = ConnectionViewModel.factory(session.monitor, session.signOut))
    val frame by connection.frame.collectAsStateWithLifecycle()
    // Kept here, so a covered page that clears returns to where the viewer was.
    val navController = rememberNavController()
    val snackbars = remember { SnackbarHostState() }
    val leave by rememberUpdatedState(onLeave)
    val signOutFailed = stringResource(R.string.connection_sign_out_failed)
    LaunchedEffect(connection) {
        connection.events.collect { event ->
            when (event) {
                ConnectionEvent.SignOutFailed -> snackbars.showSnackbar(signOutFailed)
            }
        }
    }

    // Back in front: a server found out of reach while the phone was away is asked again now, not after its back-off.
    LifecycleEventEffect(Lifecycle.Event.ON_START) { connection.onRetry() }
    PartyInBackground(session.party)
    when (val shown = frame) {
        is Frame.Covered -> CoveredScreen(shown, snackbars, connection::onRetry, connection::onSignOut, modifier)
        is Frame.Pages -> {
            val link by connection.link.collectAsStateWithLifecycle()
            val endpoint = session.connection.endpoint
            val status = ConnectionStatus(
                link,
                endpoint.serverName,
                endpoint.addresses.firstOrNull(),
                onRetry = connection::onRetry,
                onOpenDownloads = { navController.openTab(Tab.Downloads) },
            )
            Pages(navController, session, access, shareLog, status, modifier)
        }
        Frame.Left -> {
            LaunchedEffect(shown) { leave() }
            PageLoading(modifier)
        }
    }
}

@Composable
private fun externalPlayback(
    session: LibrarySession,
    players: ExternalPlayers,
    access: DownloadAccess,
): ExternalPlaybackViewModel = viewModel(
    factory = ExternalPlaybackViewModel.factory(
        session.library,
        session.streams,
        session.progress,
        session.preferences,
        players,
        session.downloads,
        access.contentUri,
    ),
)

private fun downloadsFactory(session: LibrarySession, access: DownloadAccess): ViewModelProvider.Factory = DownloadsViewModel.factory(
    session.downloads,
    session.downloadSource,
    access.notifications,
    titleDetails = session.cache::readTitle,
    detailsRevision = session.cache.detailsRevision,
    offersQuality = { (session.preferences.quality() as? Outcome.Ok)?.value?.shown != false },
)

@Composable
private fun Pages(
    navController: NavHostController,
    session: LibrarySession,
    access: DownloadAccess,
    shareLog: () -> Intent?,
    status: ConnectionStatus,
    modifier: Modifier = Modifier,
) {
    // Read where a tab draws its bar, so a change of link leaves the pages' graph as it is.
    val current = rememberUpdatedState(status)
    val entry by navController.currentBackStackEntryAsState()
    val tab = Tab.of(entry?.destination)
    val context = LocalContext.current.applicationContext
    val players = remember(context) { ExternalPlayers(context) }
    // The session's, so a page that hands a file over and the answer that comes back share it.
    val external = externalPlayback(session, players, access)
    val downloads: DownloadsViewModel = viewModel(factory = downloadsFactory(session, access))
    val party: PartyBarViewModel = viewModel(factory = PartyBarViewModel.factory(session.party, session.parties))
    val chat: PartyChatViewModel = viewModel(factory = PartyChatViewModel.factory(session.party))
    val bar by party.bar.collectAsStateWithLifecycle()
    val watching = rememberWatching(party.rooms, party::showRooms, party::onJoin)
    val snackbars = remember { SnackbarHostState() }
    DownloadEvents(downloads, snackbars)
    PartyEvents(party, snackbars)
    // The room's file opens in the built-in player, in place of one already open.
    PartyOpens(session.party) { open ->
        navController.navigate(PlayerRoute(open.titleId, open.fileId)) { popUpTo<PlayerRoute> { inclusive = true } }
    }
    val connected = status.link == Link.Connected
    val collections: CollectionsViewModel = viewModel(factory = CollectionsViewModel.factory(session.library))
    val collecting = rememberCollectionActions(collections, session.images, snackbars, connected, onDelete = navController::leaveCollection)
    val collectionEdits = rememberUpdatedState(collecting.edits)
    val menu = rememberCardMenu(session, snackbars, connected, collecting.onAdd)
    val saved: SavedViewModel = viewModel(factory = SavedViewModel.factory(session.library, downloads.badges))
    SavedMessages(saved, snackbars)
    val playing = entry?.destination?.hasRoute<PlayerRoute>() == true
    ExternalPlayback(
        external,
        players,
        snackbars,
        onPlayHere = { titleId, fileId -> navController.navigate(PlayerRoute(titleId, fileId)) },
        onHandedOver = { if (navController.currentDestination?.hasRoute<PlayerRoute>() == true) navController.popBackStack() },
    )
    // Each page keeps itself clear of the status bar. The bars below keep the pages clear of the navigation bar.
    Scaffold(
        modifier,
        contentWindowInsets = WindowInsets(0),
        // The tabs hold a message clear of the navigation bar. Without them it needs a space of its own.
        snackbarHost = { SnackbarHost(snackbars, if (tab == null) Modifier.navigationBarsPadding() else Modifier) },
        // The player shows the bar above its picture.
        topBar = { bar?.takeIf { !playing }?.let { PartyBarView(it, party) } },
        bottomBar = { if (tab != null) BottomTabs(tab, onPick = { navController.openTab(it) }) },
    ) { padding ->
        NavHost(
            navController,
            startDestination = HomeRoute,
            modifier = Modifier
                .padding(padding)
                .consumeWindowInsets(padding),
        ) {
            val shared = Shared(external, downloads, party, chat, menu, collections, collectionEdits, saved)
            tabs(navController, session, players, shared, shareLog, current, watching)
            searchPage(navController, session, shared)
            browsePages(navController, session, shared)
            savedPage(navController, session, shared)
            collectionPages(navController, session, shared)
            composable<TitleRoute> { backStackEntry ->
                TitlePage(
                    navController,
                    session,
                    shared,
                    backStackEntry.toRoute<TitleRoute>().id,
                    online = current.value.link != Link.Unreachable,
                )
            }
            composable<RatingsRoute> { backStackEntry ->
                RatingsPage(navController, session, backStackEntry.toRoute())
            }
            composable<PlayerRoute> { backStackEntry ->
                PlayerPage(navController, session, shared, backStackEntry.toRoute())
            }
        }
    }
}

private fun NavGraphBuilder.searchPage(navController: NavHostController, session: LibrarySession, shared: Shared) {
    composable<SearchRoute> {
        val search: SearchViewModel = viewModel(factory = SearchViewModel.factory(session.library))
        val results by search.results.collectAsStateWithLifecycle()
        val badges by shared.downloads.badges.collectAsStateWithLifecycle()
        SearchScreen(
            query = search.query,
            results = results,
            images = session.images,
            onQueryChange = search::onQueryChanged,
            onOpen = { navController.navigate(TitleRoute(it)) },
            onBack = { navController.navigateUp() },
            downloadBadges = badges,
            onOpenPerson = { id, name -> navController.navigate(PersonRoute(id, name)) },
            onOpenGenre = { navController.navigate(GenreRoute(it)) },
            narrowing = SearchNarrowing(
                search.filters,
                search.entry,
                search.entryText,
                onOpen = search::onEntryOpened,
                onType = search::onEntryChanged,
                onAdd = search::onEntryAdded,
                onPick = search::onDirectorPicked,
                onClose = search::onEntryClosed,
                onChange = search::onFiltersChanged,
                onBrowse = { navController.navigate(NarrowedRoute(search.query, search.filters)) },
            ),
            saved = savedTitles(shared),
        )
    }
}

private fun NavGraphBuilder.browsePages(navController: NavHostController, session: LibrarySession, shared: Shared) {
    composable<PersonRoute> { entry ->
        val person = entry.toRoute<PersonRoute>()
        BrowsePage(navController, session, shared, BrowseTarget.Person(person.id, person.name))
    }
    composable<GenreRoute> { entry ->
        BrowsePage(navController, session, shared, BrowseTarget.Genre(entry.toRoute<GenreRoute>().name))
    }
    composable<NarrowedRoute> { entry ->
        BrowsePage(navController, session, shared, entry.toRoute<NarrowedRoute>().target)
    }
}

/** Null while the list isn't known, and when the server has none. */
@Composable
private fun savedTitles(shared: Shared): SavedTitles? {
    val state by shared.saved.state.collectAsStateWithLifecycle()
    return if (state.list == null) null else savedTitles(shared, state)
}

private fun savedTitles(shared: Shared, state: SavedState): SavedTitles =
    SavedTitles(state, shared.collectionEdits.value.connected, shared.saved::onToggle, shared.saved::onRemove)

private fun NavGraphBuilder.savedPage(navController: NavHostController, session: LibrarySession, shared: Shared) {
    composable<SavedRoute> {
        val state by shared.saved.state.collectAsStateWithLifecycle()
        val badges by shared.downloads.badges.collectAsStateWithLifecycle()
        SavedScreen(
            savedTitles(shared, state),
            session.images,
            onOpen = { navController.navigate(TitleRoute(it)) },
            onSort = shared.saved::onSort,
            onFilter = shared.saved::onFilter,
            onRetry = shared.saved::onRetry,
            onBack = { navController.navigateUp() },
            downloadBadges = badges,
            menu = shared.menu.value,
        )
    }
}

private fun NavGraphBuilder.collectionPages(navController: NavHostController, session: LibrarySession, shared: Shared) {
    composable<CollectionsRoute> {
        val state by shared.collections.state.collectAsStateWithLifecycle()
        CollectionsScreen(
            state,
            session.images,
            shared.collectionEdits.value,
            onOpen = { navController.navigate(CollectionRoute(it)) },
            onRetry = shared.collections::onRetry,
            onBack = { navController.navigateUp() },
        )
    }
    composable<AddTitlesRoute> { entry ->
        val id = entry.toRoute<AddTitlesRoute>().collectionId
        val state by shared.collections.state.collectAsStateWithLifecycle()
        val titles: GridViewModel = viewModel(factory = GridViewModel.factory(session.library, MediaKind.Movie, MediaKind.Show))
        val all by titles.state.collectAsStateWithLifecycle()
        val connected = shared.collectionEdits.value.connected
        AddTitlesScreen(
            id,
            state,
            all,
            session.images,
            onToggle = if (connected) ({ shared.collections.onToggle(id, it) }) else null,
            onRetry = {
                shared.collections.onRetry()
                titles.onRetry()
            },
            onBack = { navController.navigateUp() },
        )
    }
    composable<CollectionRoute> { entry ->
        val id = entry.toRoute<CollectionRoute>().id
        val state by shared.collections.state.collectAsStateWithLifecycle()
        val badges by shared.downloads.badges.collectAsStateWithLifecycle()
        CollectionScreen(
            id,
            state,
            session.images,
            shared.collectionEdits.value,
            onOpen = { navController.navigate(TitleRoute(it)) },
            onAddTitles = { navController.navigate(AddTitlesRoute(id)) },
            onRetry = shared.collections::onRetry,
            onBack = { navController.navigateUp() },
            downloadBadges = badges,
            menu = shared.menu.value,
        )
    }
}

/** Closes the collection's page when it is the open one. */
private fun NavHostController.leaveCollection(id: Int) {
    val open = currentBackStackEntry?.takeIf { it.destination.hasRoute<CollectionRoute>() } ?: return
    if (open.toRoute<CollectionRoute>().id == id) popBackStack()
}

@Composable
private fun BrowsePage(navController: NavHostController, session: LibrarySession, shared: Shared, target: BrowseTarget) {
    val browse: BrowseViewModel =
        viewModel(factory = BrowseViewModel.factory(session.library, target, shared.downloads.badges, session.browseFilters))
    val state by browse.state.collectAsStateWithLifecycle()
    val badges by shared.downloads.badges.collectAsStateWithLifecycle()
    LifecycleEventEffect(Lifecycle.Event.ON_PAUSE) { browse.onLeft() }
    BrowseScreen(
        target = target,
        state = state,
        images = session.images,
        onOpen = { navController.navigate(TitleRoute(it)) },
        onRetry = browse::onRetry,
        onFilter = browse::onFilter,
        onBack = { navController.navigateUp() },
        downloadBadges = badges,
        menu = shared.menu.value,
        saved = savedTitles(shared),
    )
}

/** What the cards' menus do, with the question before a reset and the messages after an edit. */
@Composable
private fun rememberCardMenu(
    session: LibrarySession,
    snackbars: SnackbarHostState,
    connected: Boolean,
    onAddToCollection: ((CardTitle) -> Unit)?,
): State<CardMenu> {
    val edits: CardEditsViewModel = viewModel(factory = CardEditsViewModel.factory(session.library))
    var resetting by remember { mutableStateOf<CardTitle?>(null) }
    val resources = LocalResources.current
    LaunchedEffect(edits, resources) {
        suspend fun offerUndo(message: String, undo: () -> Unit) {
            val answer = snackbars.showSnackbar(
                message,
                actionLabel = resources.getString(R.string.card_undo),
                duration = SnackbarDuration.Short,
            )
            if (answer == SnackbarResult.ActionPerformed) undo()
        }
        edits.events.collect { event ->
            when (event) {
                CardEvent.NotSaved -> snackbars.showSnackbar(resources.getString(R.string.title_mark_not_saved))
                is CardEvent.RemovedFromContinue ->
                    offerUndo(resources.getString(R.string.card_removed_continue, event.name)) { edits.onRestoreContinue(event.titleId) }
                is CardEvent.RemovedFromRecent ->
                    offerUndo(resources.getString(R.string.card_removed_recent, event.name)) { edits.onRestoreRecent(event.titleId) }
            }
        }
    }
    resetting?.let { title ->
        ConfirmDialog(
            question = stringResource(R.string.card_reset_question, title.name),
            detail = stringResource(R.string.card_reset_detail),
            confirm = stringResource(R.string.card_reset),
            onConfirm = {
                resetting = null
                edits.onResetProgress(title.id)
            },
            onDismiss = { resetting = null },
        )
    }
    return rememberUpdatedState(
        CardMenu(
            connected,
            onResetProgress = { resetting = it },
            onRemoveFromContinue = { edits.onRemoveFromContinue(it.id, it.name) },
            onRemoveFromRecent = { edits.onRemoveFromRecent(it.id, it.name) },
            onAddToCollection = onAddToCollection,
        ),
    )
}

@Composable
private fun TitlePage(navController: NavHostController, session: LibrarySession, shared: Shared, id: Int, online: Boolean) {
    val title: TitleViewModel =
        viewModel(factory = TitleViewModel.factory(session.library, id, session.progress.pending, session.progress))
    val state by title.state.collectAsStateWithLifecycle()
    // Back from the player: the page reads where the film stopped.
    LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { title.onShown() }
    LifecycleEventEffect(Lifecycle.Event.ON_PAUSE) { title.onHidden() }
    val byFile by shared.downloads.byFile.collectAsStateWithLifecycle()
    val badges by shared.downloads.badges.collectAsStateWithLifecycle()
    val snackbars = remember { SnackbarHostState() }
    val notSaved = stringResource(R.string.title_mark_not_saved)
    LaunchedEffect(title) {
        title.events.collect { event ->
            when (event) {
                TitleEvent.MarkNotSaved -> snackbars.showSnackbar(notSaved)
            }
        }
    }
    val saved = savedTitles(shared)
    val key = state.title?.run { tmdbId?.let { TitleKey(kind, it) } }
    val file: TitleFileViewModel =
        viewModel(factory = TitleFileViewModel.factory(session.library, session.titleTracks, session.preferences, id))
    val edited by file.edited.collectAsStateWithLifecycle()
    TitleFileSheets(state.title?.name.orEmpty(), file)
    TitleScreen(
        state = state,
        images = session.images,
        snackbars = snackbars,
        onSeasonPick = title::onSeasonPicked,
        onWatchedChange = title::onWatchedChanged,
        onRetry = title::onRetry,
        onBack = { navController.navigateUp() },
        onPlay = { fileId -> shared.external.onPlay(id, fileId) },
        onOpenElsewhere = { fileId -> shared.external.onOpenElsewhere(id, fileId) },
        downloads = byFile,
        onDownload = { fileIds -> shared.downloads.onDownload(id, fileIds) },
        onWatchTogether = shared.party::onWatchTogether,
        online = online,
        downloadBadge = badges[id] ?: DownloadBadge.None,
        onRemoveDownload = shared.downloads::onRemove,
        onStopDownload = shared.downloads::onStop,
        onOpenPerson = { personId, name -> navController.navigate(PersonRoute(personId, name)) },
        onAddToCollection = shared.menu.value.onAddToCollection,
        more = listOfNotNull(key?.let { saved?.removeAction(it) }),
        onOpenRatings = { navController.navigate(RatingsRoute(id, state.season ?: 0)) },
        files = FileActions(file::onInfoOpened, file::onTracksOpened, edited),
        onOpen = { navController.navigate(TitleRoute(it)) },
        downloadBadges = badges,
        menu = shared.menu.value,
    )
}

@Composable
private fun TitleFileSheets(title: String, file: TitleFileViewModel) {
    val info by file.info.collectAsStateWithLifecycle()
    val picking by file.picking.collectAsStateWithLifecycle()
    info?.let { MediaInfoSheet(it, onRetry = file::onInfoRetry, onDismiss = file::onInfoClosed) }
    picking?.let {
        TitleTracksSheet(
            title,
            it,
            TitleTrackActions(file::onAudioPicked, file::onSubtitlesPicked, file::onTracksReset),
            onDismiss = file::onTracksClosed,
        )
    }
}

@Composable
private fun RatingsPage(navController: NavHostController, session: LibrarySession, route: RatingsRoute) {
    val ratings: EpisodeRatingsViewModel =
        viewModel(factory = EpisodeRatingsViewModel.factory(session.library, route.titleId, route.season))
    val state by ratings.state.collectAsStateWithLifecycle()
    LifecycleResumeEffect(ratings) {
        ratings.onShown()
        onPauseOrDispose { ratings.onHidden() }
    }
    EpisodeRatingsScreen(
        state,
        onSourcePick = ratings::onSourcePicked,
        onSeasonPick = ratings::onSeasonPicked,
        onRetry = ratings::onRetry,
        onBack = { navController.navigateUp() },
    )
}

@Composable
private fun PlayerPage(navController: NavHostController, session: LibrarySession, shared: Shared, route: PlayerRoute) {
    val context = LocalContext.current.applicationContext
    val external = shared.external
    val player: PlayerViewModel = viewModel(
        factory = PlayerViewModel.factory(
            session.library,
            session.streams,
            session.progress,
            route.titleId,
            route.fileId,
            session.downloads,
            session.party,
            trackDefaults = {
                session.titleTracks.over(route.titleId, (session.preferences.tracks() as? Outcome.Ok)?.value ?: PlaybackTracks())
            },
            quality = QualityChoices(session.speedTest, session.streams) {
                (session.preferences.quality() as? Outcome.Ok)?.value ?: QualitySettings()
            },
        ) { MpvPlayer(context) },
    )
    val state by player.state.collectAsStateWithLifecycle()
    val playback by player.playback.collectAsStateWithLifecycle()
    val bar by shared.party.bar.collectAsStateWithLifecycle()
    val chat by shared.chat.view.collectAsStateWithLifecycle()
    var gestures by remember { mutableStateOf(Gestures()) }
    LaunchedEffect(session.preferences) {
        gestures = (session.preferences.gestures() as? Outcome.Ok)?.value ?: Gestures()
    }
    val scope = rememberCoroutineScope()
    LaunchedEffect(state.subtitleScale) {
        if (!state.loading && state.subtitleScale != gestures.subtitleScale) {
            session.preferences.setSubtitleScale(state.subtitleScale)
        }
    }
    PlayerInSight(player)
    PlayerScreen(
        state = state,
        playback = playback,
        output = player.output,
        actions = player,
        onPlayNext = { next ->
            navController.navigate(PlayerRoute(route.titleId, next)) { popUpTo<PlayerRoute> { inclusive = true } }
        },
        // Paused and saved while the viewer picks. The other player starts where this one was. A session plays only
        // in the built-in player.
        onOpenElsewhere = if (bar == null) {
            {
                player.onSetAside()
                external.onOpenElsewhere(route.titleId, route.fileId, playback.positionS.takeIf { it > 0 })
            }
        } else {
            null
        },
        onBack = { navController.navigateUp() },
        tuning = player,
        party = bar?.let { shown -> PartyOverlay(shown, shared.party, chat?.let { PartyChatOverlay(it, shared.chat) }) },
        gestures = gestures,
        connection = player,
        quality = player,
        onEndSkipsCreditsChange = { on ->
            gestures = gestures.copy(endSkipsCredits = on)
            scope.launch { session.preferences.setEndSkipsCredits(on) }
        },
    )
}

/** Tracks active watch-together rooms while the library pages are visible. */
@Composable
private fun rememberWatching(
    roomsFlow: StateFlow<List<PartyRoomRow>>,
    onShowRooms: (Boolean) -> Unit,
    onJoin: (String) -> Unit,
): State<WatchingStatus> {
    val rooms by roomsFlow.collectAsStateWithLifecycle()
    LifecycleStartEffect(roomsFlow) {
        onShowRooms(true)
        onStopOrDispose { onShowRooms(false) }
    }
    return rememberUpdatedState(WatchingStatus(rooms, onJoin))
}

/** The view models the pages share, in the session's store. */
private class Shared(
    val external: ExternalPlaybackViewModel,
    val downloads: DownloadsViewModel,
    val party: PartyBarViewModel,
    val chat: PartyChatViewModel,
    val menu: State<CardMenu>,
    val collections: CollectionsViewModel,
    val collectionEdits: State<CollectionEdits>,
    val saved: SavedViewModel,
)

/** Says what came of a download asked for, and asks for the notification permission once the first is queued. */
@Composable
private fun DownloadEvents(downloads: DownloadsViewModel, snackbars: SnackbarHostState) {
    val problems = DownloadProblem.entries.associateWith { problemText(it) }
    val notRemoved = stringResource(R.string.downloads_not_removed)
    // The answer changes nothing: without the permission the download runs with its notification out of sight.
    val permission = rememberLauncherForActivityResult(ActivityResultContracts.RequestPermission()) {}
    val choices by downloads.choices.collectAsStateWithLifecycle()
    if (choices.isNotEmpty()) {
        DownloadQualitySheet(choices, onPick = downloads::onQualityPicked, onDismiss = { downloads.onQualityPicked(null) })
    }
    LaunchedEffect(downloads) {
        downloads.events.collect { event ->
            when (event) {
                is DownloadsEvent.Refused -> snackbars.showSnackbar(problems.getValue(event.problem))
                // Sent only on Android 13 and newer, where the permission exists.
                DownloadsEvent.AskNotifications -> if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
                    permission.launch(Manifest.permission.POST_NOTIFICATIONS)
                }
                DownloadsEvent.NotRemoved -> snackbars.showSnackbar(notRemoved)
            }
        }
    }
}

private fun NavHostController.homeCollections(list: List<CollectionView>, edits: CollectionEdits) = HomeCollections(
    list,
    edits,
    onOpen = { navigate(CollectionRoute(it)) },
    onOpenAll = { navigate(CollectionsRoute) },
)

/** Calls [onNewDay] when midnight passes with the page on screen: Upcoming is another day's then. */
@Composable
private fun NewDayEffect(onNewDay: () -> Unit) {
    val newDay by rememberUpdatedState(onNewDay)
    val lifecycle = LocalLifecycleOwner.current.lifecycle
    LaunchedEffect(lifecycle) {
        lifecycle.repeatOnLifecycle(Lifecycle.State.RESUMED) {
            while (true) {
                delay(untilTomorrow())
                newDay()
            }
        }
    }
}

private fun NavGraphBuilder.tabs(
    navController: NavHostController,
    session: LibrarySession,
    players: ExternalPlayers,
    shared: Shared,
    shareLog: () -> Intent?,
    status: State<ConnectionStatus>,
    watching: State<WatchingStatus>,
) {
    val open: (Int) -> Unit = { navController.navigate(TitleRoute(it)) }
    val search: () -> Unit = { navController.navigate(SearchRoute) }
    composable<HomeRoute> {
        val home: HomeViewModel = viewModel(factory = HomeViewModel.factory(session.library, session.progress.pending))
        val state by home.state.collectAsStateWithLifecycle()
        val badges by shared.downloads.badges.collectAsStateWithLifecycle()
        val collections by shared.collections.state.collectAsStateWithLifecycle()
        // Back from the player or another tab: Continue watching reads where the film stopped.
        LifecycleEventEffect(Lifecycle.Event.ON_RESUME) { home.onShown() }
        NewDayEffect(home::onShown)
        HomeScreen(
            state,
            session.images,
            onOpen = open,
            onSearch = search,
            onRetry = home::onRetry,
            status = status.value,
            watching = watching.value,
            downloadBadges = badges,
            menu = shared.menu.value,
            collections = collections.list?.let { navController.homeCollections(it, shared.collectionEdits.value) },
            saved = savedTitles(shared)?.let { titles -> HomeSaved(titles, onOpenAll = { navController.navigate(SavedRoute) }) },
        )
    }
    composable<MoviesRoute> {
        val movies: GridViewModel = viewModel(factory = GridViewModel.factory(session.library, MediaKind.Movie))
        val state by movies.state.collectAsStateWithLifecycle()
        val badges by shared.downloads.badges.collectAsStateWithLifecycle()
        GridScreen(
            title = stringResource(R.string.tab_movies),
            empty = stringResource(R.string.library_no_movies),
            state = state,
            images = session.images,
            onOpen = open,
            onSearch = search,
            onRetry = movies::onRetry,
            onFilter = movies::onFilter,
            status = status.value,
            watching = watching.value,
            downloadBadges = badges,
            menu = shared.menu.value,
        )
    }
    composable<ShowsRoute> {
        val shows: GridViewModel = viewModel(factory = GridViewModel.factory(session.library, MediaKind.Show))
        val state by shows.state.collectAsStateWithLifecycle()
        val badges by shared.downloads.badges.collectAsStateWithLifecycle()
        GridScreen(
            title = stringResource(R.string.tab_shows),
            empty = stringResource(R.string.library_no_shows),
            state = state,
            images = session.images,
            onOpen = open,
            onSearch = search,
            onRetry = shows::onRetry,
            onFilter = shows::onFilter,
            status = status.value,
            watching = watching.value,
            downloadBadges = badges,
            menu = shared.menu.value,
        )
    }
    composable<DownloadsRoute> {
        val state by shared.downloads.state.collectAsStateWithLifecycle()
        DownloadsScreen(
            state,
            session.images,
            onPlay = shared.external::onPlay,
            onRetry = shared.downloads::onRetry,
            onStop = shared.downloads::onStop,
            onRemove = shared.downloads::onRemove,
            status = status.value,
            watching = watching.value,
            onOpen = open,
        )
    }
    composable<SettingsRoute> { SettingsPage(session, players, shareLog, status.value, watching.value) }
}

/** Settings, with the events it shows as snackbars, and Share log started off the main thread. */
@Composable
private fun SettingsPage(
    session: LibrarySession,
    players: ExternalPlayers,
    shareLog: () -> Intent?,
    status: ConnectionStatus,
    watching: WatchingStatus,
) {
    val settings: SettingsViewModel = viewModel(
        factory = SettingsViewModel.factory(
            session.account,
            session.preferences,
            session.signOut,
            session.downloads.all,
            session.accountProfile,
            players,
        ),
    )
    val state by settings.state.collectAsStateWithLifecycle()
    val snackbars = remember { SnackbarHostState() }
    val signOutFailed = stringResource(R.string.connection_sign_out_failed)
    val notSaved = stringResource(R.string.settings_player_not_saved)
    val gestureNotSaved = stringResource(R.string.settings_playback_not_saved)
    val themeNotSaved = stringResource(R.string.settings_theme_not_saved)
    val nameUpdated = stringResource(R.string.settings_rename_updated)
    val nameQueued = stringResource(R.string.settings_rename_queued)
    val logNotShared = stringResource(R.string.settings_log_not_shared)
    val context = LocalContext.current
    val scope = rememberCoroutineScope()
    LaunchedEffect(settings) {
        settings.events.collect { event ->
            when (event) {
                SettingsEvent.SignOutFailed -> snackbars.showSnackbar(signOutFailed)
                SettingsEvent.NotSaved -> snackbars.showSnackbar(notSaved)
                SettingsEvent.GestureNotSaved -> snackbars.showSnackbar(gestureNotSaved)
                SettingsEvent.ThemeNotSaved -> snackbars.showSnackbar(themeNotSaved)
                SettingsEvent.NameUpdated -> snackbars.showSnackbar(nameUpdated)
                SettingsEvent.NameQueued -> snackbars.showSnackbar(nameQueued)
            }
        }
    }
    SettingsScreen(
        state,
        snackbars,
        onPlayerChange = settings::onPlayerChosen,
        onAnotherPlayerPick = settings::onAnotherPlayerPicked,
        onPickerDismiss = settings::onPickerDismissed,
        onSignOut = settings::onSignOut,
        onThemeChange = settings::onThemeChosen,
        onRenameStart = settings::onRenameStart,
        renameInput = settings.renameInput,
        onRenameChange = settings::onRenameChange,
        onRenameSave = settings::onRenameSave,
        onRenameDismiss = settings::onRenameDismiss,
        playback = PlaybackSettingsActions(
            onSkipChange = settings::onSkipChosen,
            onAudioLanguageChange = settings::onAudioLanguageChosen,
            onSubtitlesChange = settings::onSubtitlesChosen,
            onSwipesChange = settings::onSwipesChanged,
            onHorizontalSeekChange = settings::onHorizontalSeekChanged,
            onHoldSpeedChange = settings::onHoldSpeedChosen,
            onChaptersChange = settings::onChaptersChanged,
            onVolumeBoostChange = settings::onVolumeBoostChanged,
            onFloatOnHomeChange = settings::onFloatOnHomeChanged,
            onChatBubblesChange = settings::onChatBubblesChanged,
            onEndSkipsCreditsChange = settings::onEndSkipsCreditsChanged,
            onQualityShownChange = settings::onQualityShownChanged,
            onQualityAtHomeChange = settings::onQualityAtHomeChosen,
            onQualityAwayChange = settings::onQualityAwayChosen,
        ),
        onShareLog = {
            scope.launch {
                val share = withContext(Dispatchers.IO) { shareLog() }
                if (share == null) snackbars.showSnackbar(logNotShared) else context.startActivity(share)
            }
        },
        status = status,
        watching = watching,
    )
}

@Composable
internal fun BottomTabs(current: Tab, onPick: (Tab) -> Unit, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    Surface(modifier.fillMaxWidth(), color = colors.surfaceContainerLow) {
        Column(Modifier.fillMaxWidth()) {
            ReelCabinRule()
            Row(
                Modifier
                    .fillMaxWidth()
                    .navigationBarsPadding()
                    .padding(horizontal = 8.dp, vertical = 6.dp)
                    .selectableGroup(),
                horizontalArrangement = Arrangement.spacedBy(4.dp),
            ) {
                Tab.entries.forEach { tab ->
                    BottomTabItem(
                        tab = tab,
                        selected = tab == current,
                        onClick = { onPick(tab) },
                        modifier = Modifier.weight(1f),
                    )
                }
            }
        }
    }
}

@Composable
private fun BottomTabItem(tab: Tab, selected: Boolean, onClick: () -> Unit, modifier: Modifier = Modifier) {
    val colors = MaterialTheme.colorScheme
    val shape = RoundedCornerShape(8.dp)
    Column(
        modifier
            .heightIn(min = 52.dp)
            .clip(shape)
            .background(if (selected) colors.surfaceContainerHighest else Color.Transparent)
            .clickable(role = Role.Tab, onClick = onClick)
            .semantics { this.selected = selected }
            .padding(horizontal = 4.dp, vertical = 6.dp),
        horizontalAlignment = Alignment.CenterHorizontally,
        verticalArrangement = Arrangement.spacedBy(3.dp, Alignment.CenterVertically),
    ) {
        Box(
            Modifier
                .width(18.dp)
                .height(3.dp)
                .clip(RoundedCornerShape(2.dp))
                .background(if (selected) colors.tertiary else Color.Transparent),
        )
        Icon(
            imageVector = tab.icon(),
            contentDescription = null,
            tint = if (selected) colors.tertiary else colors.onSurfaceVariant,
            modifier = Modifier.size(20.dp),
        )
        Text(
            stringResource(tab.label),
            style = MaterialTheme.typography.labelSmall,
            fontWeight = if (selected) FontWeight.SemiBold else FontWeight.Medium,
            color = if (selected) colors.onSurface else colors.onSurfaceVariant,
            maxLines = 1,
            softWrap = false,
            overflow = TextOverflow.Ellipsis,
        )
    }
}

/** One page per tab: going back to a tab finds it as it was left, and Back from any tab ends at Home. */
private fun NavHostController.openTab(tab: Tab) {
    navigate(tab.route) {
        popUpTo(graph.findStartDestination().id) { saveState = true }
        launchSingleTop = true
        restoreState = true
    }
}
