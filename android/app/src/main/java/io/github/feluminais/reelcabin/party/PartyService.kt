package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.CreatePartyRequest
import io.github.feluminais.reelcabin.net.PartyCommand
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyControlRequest
import io.github.feluminais.reelcabin.net.PartyLines
import io.github.feluminais.reelcabin.net.PartyMessage
import io.github.feluminais.reelcabin.net.PartyMessageRequest
import io.github.feluminais.reelcabin.net.PartyState
import io.github.feluminais.reelcabin.net.PartyStatus
import io.github.feluminais.reelcabin.net.PartySummary
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.channels.BufferOverflow
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.launch
import java.net.URLEncoder

/** What the server tells of its rooms by itself. */
public sealed interface PartyNews {
    /** A room changed, or the connection came back after changes may have gone unheard: what changed has to be asked for. */
    public data object Changed : PartyNews

    /**
     * The new state of the room this phone is in. States can arrive out of order, which their seq tells. A server from
     * before this says [Changed] instead.
     */
    public data class State(val room: PartyState) : PartyNews

    /** What is new in the chat of the room this phone is in. The room itself is as it was. */
    public data class Lines(val lines: PartyLines) : PartyNews
}

/**
 * The watch-together rooms of the server this phone joined. A room that isn't there, or whose file this account can't
 * reach, reads as null.
 */
public interface PartyService : PartyChatService {
    /** What the server tells by itself. */
    public val news: Flow<PartyNews>

    public suspend fun list(): Outcome<List<PartySummary>>

    /** Opens a room on the file with this phone as its host, after taking it out of any other room. */
    public suspend fun create(fileId: Int): Outcome<PartyState?>

    public suspend fun get(id: String): Outcome<PartyState?>

    /** Seats this phone in the room, after taking it out of any other room. */
    public suspend fun join(id: String): Outcome<PartyState?>

    /** Leaves room [id] only. The server answers the same when this phone isn't in it. */
    public suspend fun leave(id: String): Outcome<Unit>

    /** The room's state, whether or not the command took. */
    public suspend fun command(id: String, command: PartyCommand): Outcome<PartyState?>

    public suspend fun setControl(id: String, control: PartyControl): Outcome<PartyState?>

    public suspend fun report(id: String, status: PartyStatus): Outcome<PartyState?>
}

/**
 * [PartyService] over the API. Each failure is told to the [monitor], which shows the states that hold.
 *
 * Keep in step with RemotePartyService.cs: the routes, a 404 read as null, a connection that comes back counting as a
 * change, and an event that brings the room along not counting as one.
 *
 * @param scope listens to the [monitor] for as long as the session lasts.
 */
public class RemotePartyService(private val api: Api, private val monitor: ConnectionMonitor, scope: CoroutineScope) : PartyService {
    // The newest matter most: a state is the whole room.
    private val _news = MutableSharedFlow<PartyNews>(extraBufferCapacity = NEWS_KEPT, onBufferOverflow = BufferOverflow.DROP_OLDEST)
    override val news: Flow<PartyNews> = _news.asSharedFlow()

    init {
        scope.launch {
            monitor.events.collect { event ->
                when (event.name) {
                    // A phone in the room gets its new state along. Without one, or with one this version can't read, it asks.
                    PARTY_CHANGED -> {
                        val state = event.read(PartyState.serializer())
                        _news.tryEmit(if (state != null) PartyNews.State(state) else PartyNews.Changed)
                    }
                    PARTY_CHAT -> event.read(PartyLines.serializer())?.let { _news.tryEmit(PartyNews.Lines(it)) }
                }
            }
        }
        scope.launch {
            var down = false
            monitor.state.collect { state ->
                when {
                    state == ConnectionState.Connected -> {
                        if (down) _news.tryEmit(PartyNews.Changed)
                        down = false
                    }
                    // A retry passes through Connecting, which says nothing about what was missed.
                    state != ConnectionState.Connecting -> down = true
                }
            }
        }
    }

    override suspend fun list(): Outcome<List<PartySummary>> = told(apiCall { api.get<List<PartySummary>>(ROOMS) })

    override suspend fun create(fileId: Int): Outcome<PartyState?> =
        orNull { api.send<PartyState>(POST, ROOMS, CreatePartyRequest(fileId)) }

    override suspend fun get(id: String): Outcome<PartyState?> = orNull { api.get<PartyState>(route(id)) }

    override suspend fun join(id: String): Outcome<PartyState?> = orNull { api.send<PartyState>(POST, route(id, "join")) }

    override suspend fun leave(id: String): Outcome<Unit> = told(apiCall { api.send<Unit>(POST, route(id, "leave")) })

    override suspend fun command(id: String, command: PartyCommand): Outcome<PartyState?> =
        orNull { api.send<PartyState>(POST, route(id, "command"), command) }

    override suspend fun setControl(id: String, control: PartyControl): Outcome<PartyState?> =
        orNull { api.send<PartyState>(PUT, route(id, "control"), PartyControlRequest(control)) }

    override suspend fun report(id: String, status: PartyStatus): Outcome<PartyState?> =
        orNull { api.send<PartyState>(PUT, route(id, "status"), status) }

    override suspend fun say(id: String, text: String): Outcome<PartyMessage?> =
        orNull { api.send<PartyMessage>(POST, route(id, "messages"), PartyMessageRequest(text)) }

    override suspend fun messages(id: String, after: Long): Outcome<List<PartyMessage>?> =
        orNull { api.get<List<PartyMessage>>(route(id, "messages") + "?after=$after") }

    private suspend fun <T : Any> orNull(call: suspend () -> T): Outcome<T?> {
        val outcome = told(apiCall { call() })
        return if ((outcome as? Outcome.Err)?.error == AppError.Api(ApiErrorCode.NotFound)) Outcome.Ok(null) else outcome
    }

    private fun <T> told(outcome: Outcome<T>): Outcome<T> {
        if (outcome is Outcome.Err) monitor.report(outcome.error)
        return outcome
    }

    private companion object {
        const val PARTY_CHANGED = "party-changed"
        const val PARTY_CHAT = "party-chat"
        const val NEWS_KEPT = 16
        const val ROOMS = "parties"
        const val POST = "POST"
        const val PUT = "PUT"

        fun route(id: String, action: String? = null): String {
            val escaped = URLEncoder.encode(id, Charsets.UTF_8.name()).replace("+", "%20")
            return if (action == null) "$ROOMS/$escaped" else "$ROOMS/$escaped/$action"
        }
    }
}
