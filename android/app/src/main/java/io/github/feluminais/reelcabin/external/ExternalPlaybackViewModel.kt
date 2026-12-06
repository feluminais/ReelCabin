package io.github.feluminais.reelcabin.external

import android.content.Intent
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.core.ioCall
import io.github.feluminais.reelcabin.downloads.LocalDownloads
import io.github.feluminais.reelcabin.downloads.LocalVideo
import io.github.feluminais.reelcabin.library.LibraryRepository
import io.github.feluminais.reelcabin.library.PlayerChoice
import io.github.feluminais.reelcabin.library.Preferences
import io.github.feluminais.reelcabin.net.ExtraKind
import io.github.feluminais.reelcabin.net.ExtraReply
import io.github.feluminais.reelcabin.net.FileReply
import io.github.feluminais.reelcabin.player.PlayerProblem
import io.github.feluminais.reelcabin.player.ProgressOutbox
import io.github.feluminais.reelcabin.player.StreamUrls
import io.github.feluminais.reelcabin.player.WatchRules
import io.github.feluminais.reelcabin.player.problemOf
import io.github.feluminais.reelcabin.player.resumeAt
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.launch
import kotlinx.coroutines.withContext
import java.io.File

/** The players to choose from; [builtIn] puts this app's own player first. */
public data class PlayerPick(val players: List<ExternalPlayer>, val builtIn: Boolean)

/** [picker]: the viewer is choosing a player. [asking]: the name of a player that didn't say whether the file was finished. */
public data class ExternalState(val picker: PlayerPick? = null, val asking: String? = null)

public sealed interface ExternalEvent {
    /** Open the file in the built-in player. */
    public data class PlayHere(val titleId: Int, val fileId: Int) : ExternalEvent

    /** Start [player] on [url]; its answer goes to [ExternalPlaybackViewModel.onReturned]. */
    public data class Start(
        val player: ExternalPlayer,
        val url: String,
        val title: String,
        val startS: Double,
        val subtitleUrls: List<String>,
    ) : ExternalEvent

    /** The file couldn't be handed over, or its stream failed while the other player had it. */
    public data class Problem(val problem: PlayerProblem) : ExternalEvent

    /** Android found no app to start: [label] was uninstalled since the list was made. */
    public data class NotOpened(val label: String) : ExternalEvent
}

/**
 * Plays files in other video apps through the stream proxy, by the player setting: Built-in plays here, Ask shows the
 * picker, Another player starts the chosen app or shows the picker when that app is gone. The URLs stay handed out
 * until the player answers, so the proxy and its foreground service live through the whole film.
 *
 * The answer is saved by the built-in player's rules: a position is saved and marks the file watched at 90%, a finish
 * marks it watched, a player that closed before playing saves and asks nothing, and a player that says nothing leads to
 * "Did you finish?", which stays in [state] until Yes or No. A stream that failed meanwhile is shown, and the player's
 * end then never counts as watched.
 *
 * A downloaded file goes over as a content URI that lets the player read it, with no stream and no connection.
 *
 * @param contentUri the content URI another app may read [File] by.
 * @param results reads a player's answer; [ExternalResults.read] outside tests.
 */
public class ExternalPlaybackViewModel(
    private val library: LibraryRepository,
    private val streams: StreamUrls,
    private val outbox: ProgressOutbox,
    private val preferences: Preferences,
    private val players: InstalledPlayers,
    private val local: LocalDownloads,
    private val contentUri: (File) -> String,
    private val results: (packageName: String, resultCode: Int, data: Intent?) -> ExternalResult = ExternalResults::read,
    private val io: CoroutineDispatcher = Dispatchers.IO,
) : ViewModel() {
    private val _state = MutableStateFlow(ExternalState())
    public val state: StateFlow<ExternalState> = _state.asStateFlow()

    private val _events = MutableSharedFlow<ExternalEvent>(extraBufferCapacity = 1)
    public val events: SharedFlow<ExternalEvent> = _events.asSharedFlow()

    // The file waiting for the viewer to pick a player.
    private var request: Request? = null

    // The file another player has, until it answers.
    private var handed: Handed? = null

    // The file "Did you finish?" is about.
    private var asking: Int? = null

    init {
        viewModelScope.launch {
            streams.failures.collect { (url, code) -> handed?.takeIf { it.video == url }?.failure = problemOf(code) }
        }
    }

    /** Play from a title page, by the player setting. */
    public fun onPlay(titleId: Int, fileId: Int) {
        viewModelScope.launch {
            val choice = (preferences.player() as? Outcome.Ok)?.value ?: PlayerChoice.BuiltIn
            if (choice == PlayerChoice.BuiltIn) {
                _events.tryEmit(ExternalEvent.PlayHere(titleId, fileId))
                return@launch
            }
            val installed = installed()
            val wanted = Request(titleId, fileId, startS = null, keepsChoice = choice == PlayerChoice.AnotherPlayer)
            val chosen = if (choice == PlayerChoice.AnotherPlayer) {
                (preferences.anotherPlayer() as? Outcome.Ok)?.value?.let { name -> installed.firstOrNull { it.packageName == name } }
            } else {
                null
            }
            if (chosen != null) start(wanted, chosen) else ask(wanted, PlayerPick(installed, builtIn = true))
        }
    }

    /** "Open in another player": from a title page with [startS] null, or from the built-in player where it is. */
    public fun onOpenElsewhere(titleId: Int, fileId: Int, startS: Double? = null) {
        viewModelScope.launch {
            ask(Request(titleId, fileId, startS, keepsChoice = false), PlayerPick(installed(), builtIn = false))
        }
    }

    /** [player] null is the built-in player. */
    public fun onPicked(player: ExternalPlayer?) {
        val wanted = request ?: return
        request = null
        _state.update { it.copy(picker = null) }
        if (player == null) {
            _events.tryEmit(ExternalEvent.PlayHere(wanted.titleId, wanted.fileId))
            return
        }
        viewModelScope.launch {
            // It stands in for the chosen player that's gone. Unsaved, it is asked for again next time; the film plays anyway.
            if (wanted.keepsChoice) preferences.setAnotherPlayer(player.packageName)
            start(wanted, player)
        }
    }

    public fun onPickerDismissed() {
        request = null
        _state.update { it.copy(picker = null) }
    }

    /** The other player closed, with its answer. One that comes after the app was restarted has no file to go to. */
    public fun onReturned(resultCode: Int, data: Intent?) {
        val done = handed ?: return
        letGo()
        when (val result = results(done.player.packageName, resultCode, data)) {
            is ExternalResult.Position -> {
                val durationS = result.durationS ?: done.durationS
                outbox.save(done.fileId, result.positionS, durationS)
                if (WatchRules.isWatched(result.positionS, durationS)) outbox.setWatched(done.fileId, true)
            }
            ExternalResult.Finished -> if (done.failure == null) outbox.setWatched(done.fileId, true)
            ExternalResult.NotStarted -> Unit
            ExternalResult.Unknown -> if (done.failure == null) {
                asking = done.fileId
                _state.update { it.copy(asking = done.player.label) }
            }
        }
        done.failure?.let { _events.tryEmit(ExternalEvent.Problem(it)) }
    }

    /** The answer to "Did you finish?". No keeps what the server has. */
    public fun onFinishedAnswered(finished: Boolean) {
        val fileId = asking ?: return
        asking = null
        _state.update { it.copy(asking = null) }
        if (finished) outbox.setWatched(fileId, true)
    }

    /** Android couldn't start the player handed the file. */
    public fun onNotOpened() {
        val done = handed ?: return
        letGo()
        _events.tryEmit(ExternalEvent.NotOpened(done.player.label))
    }

    override fun onCleared() {
        letGo()
    }

    private suspend fun installed(): List<ExternalPlayer> =
        (ioCall { withContext(io) { players.installed() } } as? Outcome.Ok)?.value.orEmpty()

    private fun ask(wanted: Request, pick: PlayerPick) {
        request = wanted
        _state.update { it.copy(picker = pick) }
    }

    private suspend fun start(wanted: Request, player: ExternalPlayer) {
        val video = (ioCall { withContext(io) { local.local(wanted.fileId) } } as? Outcome.Ok)?.value
        if (video != null) return startLocal(wanted, player, video)
        val file = when (val outcome = library.file(wanted.fileId)) {
            is Outcome.Err -> return problem(problemOf(outcome.error))
            is Outcome.Ok -> outcome.value ?: return problem(PlayerProblem.NotShared)
        }
        // Without them the file still plays, with the subtitles inside it.
        val extras = (library.extras(wanted.fileId) as? Outcome.Ok)?.value.orEmpty()
        // A player that never answered gives up its file now.
        letGo()
        val urls = mutableListOf<String>()
        if (ioCall { withContext(io) { handOut(file, extras, urls) } } is Outcome.Err) {
            urls.forEach(streams::release)
            return problem(PlayerProblem.NoPlayer)
        }
        val startS = wanted.startS ?: resumeAt(file, outbox.waiting(wanted.fileId))
        handed = Handed(wanted.fileId, player, urls, file.durationS ?: 0.0)
        val title = listOfNotNull(file.title, file.episodeLabel).joinToString(" ")
        _events.tryEmit(ExternalEvent.Start(player, urls.first(), title, startS, urls.drop(1)))
    }

    // Starts where the built-in player would: asks the server for its latest place when reachable so the newer of
    // phone and PC wins; offline, uses the outbox or the place saved with the download.
    private suspend fun startLocal(wanted: Request, player: ExternalPlayer, video: LocalVideo) {
        val file = if (library.connected) (library.file(wanted.fileId) as? Outcome.Ok)?.value else null
        letGo()
        val startS = wanted.startS ?: if (file != null) {
            resumeAt(file, outbox.waiting(wanted.fileId))
        } else {
            resumeAt(video, outbox.waiting(wanted.fileId))
        }
        handed = Handed(wanted.fileId, player, emptyList(), file?.durationS ?: video.durationS)
        val title = listOfNotNull(video.title, video.episodeLabel).joinToString(" ")
        _events.tryEmit(ExternalEvent.Start(player, contentUri(video.file), title, startS, video.subtitles.map(contentUri)))
    }

    /** The video's URL first, then those of its subtitle files, each added as it is handed out. */
    private fun handOut(file: FileReply, extras: List<ExtraReply>, urls: MutableList<String>) {
        urls += streams.urlFor(file.fileId, file.fileName)
        extras.filter { it.kind == ExtraKind.Subtitle }.forEach { urls += streams.extraUrlFor(file.fileId, it.n, it.name) }
    }

    private fun letGo() {
        handed?.urls?.forEach(streams::release)
        handed = null
    }

    private fun problem(problem: PlayerProblem) {
        _events.tryEmit(ExternalEvent.Problem(problem))
    }

    private class Request(val titleId: Int, val fileId: Int, val startS: Double?, val keepsChoice: Boolean)

    // [urls] are the stream URLs handed out; a downloaded file has none.
    private class Handed(val fileId: Int, val player: ExternalPlayer, val urls: List<String>, val durationS: Double) {
        val video: String? = urls.firstOrNull()

        // Why its stream failed, once it has.
        var failure: PlayerProblem? = null
    }

    public companion object {
        public fun factory(
            library: LibraryRepository,
            streams: StreamUrls,
            outbox: ProgressOutbox,
            preferences: Preferences,
            players: InstalledPlayers,
            local: LocalDownloads,
            contentUri: (File) -> String,
        ): ViewModelProvider.Factory = viewModelFactory {
            initializer { ExternalPlaybackViewModel(library, streams, outbox, preferences, players, local, contentUri) }
        }
    }
}
