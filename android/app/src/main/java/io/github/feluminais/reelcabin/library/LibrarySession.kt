package io.github.feluminais.reelcabin.library

import android.os.SystemClock
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.ViewModelStoreOwner
import coil3.ImageLoader
import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.connect.SavedConnection
import io.github.feluminais.reelcabin.connect.ServerFinder
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.DownloadSource
import io.github.feluminais.reelcabin.downloads.DownloadsRepository
import io.github.feluminais.reelcabin.downloads.Owner
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.ConnectionSpeedTest
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.ServerLocator
import io.github.feluminais.reelcabin.party.PartyService
import io.github.feluminais.reelcabin.party.PartySession
import io.github.feluminais.reelcabin.party.RemotePartyService
import io.github.feluminais.reelcabin.player.ProgressOutbox
import io.github.feluminais.reelcabin.player.StreamProxy
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.Job
import kotlinx.coroutines.SupervisorJob
import kotlinx.coroutines.cancel
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.transformLatest
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import java.io.File
import java.time.Instant
import kotlin.time.Duration.Companion.minutes

/**
 * Everything that talks to the joined server, for as long as the phone stays signed in to it. Its view models live in
 * its own store, so closing it ends them along with its connection.
 *
 * @param parent the app's scope. The session runs in a child of it.
 * @param outboxes the folder of every account's own files. Its unsent progress outlives the session until the server has
 *   it, and no other account's session sends it. The tracks picked for its titles stay.
 * @param downloads the app's downloads: they go on when the server is back, and lock when it signs this phone out.
 * @param inFront whether the app is on screen.
 * @param playing told true when something starts streaming and false when the last stream is let go.
 * @param images makes the poster loader for this session's [Api].
 */
@Suppress("LongParameterList") // one per part of the app the session uses
public class LibrarySession(
    public val connection: SavedConnection,
    public val account: Account,
    public val preferences: Preferences,
    finder: ServerFinder,
    parent: CoroutineScope,
    outboxes: File,
    public val downloads: DownloadsRepository,
    inFront: Flow<Boolean>,
    playing: (Boolean) -> Unit,
    images: (Api) -> ImageLoader,
) : ViewModelStoreOwner {
    private val scope = CoroutineScope(parent.coroutineContext + SupervisorJob(parent.coroutineContext[Job]))
    private val fingerprint = connection.endpoint.fingerprint

    public val api: Api = Api(
        connection.endpoint,
        account::token,
        ServerLocator(finder, fingerprint, scope, reached = { account.remember(fingerprint, it) }),
    )
    public val monitor: ConnectionMonitor = ConnectionMonitor(api)
    public val cache: LibraryCache = LibraryCache(LibraryCache.folderIn(outboxes, fingerprint, connection.accountName))
    public val progress: ProgressOutbox =
        ProgressOutbox(api, ProgressOutbox.fileIn(outboxes, fingerprint, connection.accountName), places = downloads, clock = Instant::now)
    public val titleTracks: TitleTracks = TitleTracks(TitleTracks.fileIn(outboxes, fingerprint, connection.accountName))
    public val library: LibraryRepository = LibraryRepository(
        api,
        monitor,
        scope,
        places = downloads,
        cache = cache,
        savedTitle = { downloads.savedTitle(it).details },
        onReconnected = {
            progress.flush()
            refreshDownloadedTitles()
        },
    )
    public val accountProfile: AccountProfile = AccountProfile(
        connection,
        api,
        monitor,
        account,
        onRenamed = { oldName, newName ->
            progress.moveTo(ProgressOutbox.fileIn(outboxes, fingerprint, newName))
            cache.moveTo(LibraryCache.folderIn(outboxes, fingerprint, newName))
            titleTracks.moveTo(TitleTracks.fileIn(outboxes, fingerprint, newName))
            val from = Owner(oldName, fingerprint)
            val to = Owner(newName, fingerprint)
            downloads.renameOwner(from, to)
            if (monitor.state.value == ConnectionState.Connected) downloads.resume(to)
        },
    )
    public val signOut: SignOut = SignOut(
        api,
        monitor,
        account,
        downloads,
        scope,
        beforeSignOut = { if (accountProfile.state.value.pendingAccountName != null) accountProfile.sync() },
        onSignedOut = { cache.clear() },
    )
    private val streaming = MutableStateFlow(false)
    public val streams: StreamProxy = StreamProxy(
        api,
        onListening = {
            streaming.value = it
            playing(it)
        },
    )
    public val speedTest: ConnectionSpeedTest = ConnectionSpeedTest(api, SystemClock::elapsedRealtimeNanos)
    public val downloadSource: DownloadSource = DownloadSource(api) { Owner(accountProfile.state.value.accountName, fingerprint) }
    public val parties: PartyService = RemotePartyService(api, monitor, scope)
    public val browseFilters: KeptFilters = KeptFilters(SystemClock::elapsedRealtime)

    /**
     * The watch-together room this phone is in. A session closed without leaving drops out once its reports stop. Its
     * clock counts deep sleep, so server time and the time out of sight stay right across a locked phone.
     */
    public val party: PartySession = PartySession(
        parties,
        scope,
        monotonicMs = SystemClock::elapsedRealtime,
        wallMs = System::currentTimeMillis,
        main = Dispatchers.Main,
    )

    // Only that progress was sent matters, and one signal covers any number of sends.
    private val progressSent = Channel<Unit>(Channel.CONFLATED)

    // Made when a poster is first shown.
    private val loader = lazy { images(api) }
    public val images: ImageLoader by loader

    override val viewModelStore: ViewModelStore = ViewModelStore()

    // Out of sight with nothing under way, nobody sees what the server tells, and each of its keep-alives wakes the phone.
    @OptIn(ExperimentalCoroutinesApi::class)
    private val connectionNeeded = combine(inFront, streaming, party.state, downloads.all) { shown, plays, room, files ->
        shown || plays || room != null || files.any { it.state in DownloadsRepository.COMING }
    }.distinctUntilChanged().transformLatest { needed ->
        if (!needed) delay(REST_AFTER)
        emit(needed)
    }

    /** The monitor's watch, which ends once this phone has signed out here: nothing it hears can matter after. */
    internal val watching: Job = scope.launch { monitor.run(connectionNeeded) }

    init {
        scope.launch {
            signOut.progress.first { it == SignOutProgress.SignedOut }
            watching.cancel()
        }
        scope.launch { progress.run(monitor.state, onFlushed = { progressSent.trySend(Unit) }) }
        scope.launch {
            progressSent.receiveAsFlow().collectLatest {
                library.awaitNoPlayer()
                refreshDownloadedTitles()
                library.notifyChanged()
            }
        }
        scope.launch { followDownloads() }
        scope.launch {
            monitor.state.collect { state ->
                if (state == ConnectionState.Connected) accountProfile.sync()
            }
        }
        scope.launch {
            monitor.events.collect { event ->
                if (event.name == AccountProfile.ACCOUNT_CHANGED_EVENT) accountProfile.sync()
            }
        }
    }

    private suspend fun refreshDownloadedTitles() {
        val ids = downloads.all.value.map { it.titleId }.distinct()
        if (ids.isNotEmpty()) library.refreshTitles(ids)
    }

    // Signed out by the server, not from this phone: the files stay, locked until the same account signs in again.
    private suspend fun followDownloads() {
        combine(monitor.state, signOut.progress) { state, signing ->
            when {
                state == ConnectionState.SignedOut && signing == SignOutProgress.SignedIn -> DownloadsTurn.Lock
                state == ConnectionState.Connected -> DownloadsTurn.Resume
                else -> null
            }
        }.distinctUntilChanged().collect { turn ->
            when (turn) {
                DownloadsTurn.Lock -> downloads.lock()
                DownloadsTurn.Resume -> downloads.resume(downloadSource.owner)
                null -> Unit
            }
        }
    }

    private enum class DownloadsTurn { Lock, Resume }

    /** On the main thread: its view models end there. */
    public fun close() {
        viewModelStore.clear()
        scope.cancel()
        if (loader.isInitialized()) loader.value.shutdown()
    }

    private companion object {
        // Long enough to send where a film stopped, and for a look at another app.
        val REST_AFTER = 1.minutes
    }
}

/** The one open [LibrarySession], made from the saved connection when first asked for. On the main thread only. */
public class Sessions(private val account: Account, private val open: (SavedConnection) -> LibrarySession) {
    private val gate = Mutex()
    private var current: LibrarySession? = null

    // Counts closes, so a session asked for before one and read after it isn't opened.
    private var closes = 0

    /** The open session, or null when no connection is saved: the phone has signed out. */
    public suspend fun current(): LibrarySession? = gate.withLock {
        current?.let { return it }
        val asked = closes
        val saved = (account.saved() as? Outcome.Ok)?.value ?: return null
        if (asked != closes) return null
        open(saved).also { current = it }
    }

    /** Ends the open session, before Connect. */
    public fun close() {
        closes++
        current?.close()
        current = null
    }
}
