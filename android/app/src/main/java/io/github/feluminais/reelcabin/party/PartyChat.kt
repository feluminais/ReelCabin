package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ApiErrorCode
import io.github.feluminais.reelcabin.net.PartyLines
import io.github.feluminais.reelcabin.net.PartyMessage
import io.github.feluminais.reelcabin.net.PartyState
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.launch
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds

/** The chat of the server's rooms, for those in them. */
public interface PartyChatService {
    /** The line it became, or null when this phone isn't in the room. */
    public suspend fun say(id: String, text: String): Outcome<PartyMessage?>

    /** The lines after [after], oldest first, or null when this phone isn't in the room. */
    public suspend fun messages(id: String, after: Long): Outcome<List<PartyMessage>?>
}

/** What became of something written into a room's chat. */
public enum class SayOutcome { Said, NotSeated, BadText, TooFast, Unreachable }

/**
 * The chat of a room as this phone knows it, oldest line first. [historyEnd] is the newest line there was when the phone
 * came in: what follows is news to it.
 */
public data class PartyChatState(val roomId: String, val historyEnd: Long, val lines: List<PartyMessage> = emptyList())

/**
 * The chat of the room a session is in, as this phone has heard it. It lives in memory only and goes with the room.
 *
 * Lines arrive by themselves and are taken in by id, so one that comes twice is one line. When one is missing, after a
 * lost connection for example, everything since the last known line is asked for.
 *
 * Keep in step with PartyChat.cs, which runs the same cases in tests/fixtures/party-chat.
 */
public class PartyChat internal constructor(
    private val service: PartyChatService,
    private val scope: CoroutineScope,
    private val monotonicMs: () -> Long,
) {
    private val gate = Any()

    // Guarded by gate.
    private var roomId: String? = null
    private var lastId = 0L
    private var serversLastId = 0L
    private var behindSinceMs: Long? = null
    private var failedAtMs: Long? = null
    private var fetching = false
    private var fetchAgain = false

    private val _state = MutableStateFlow<PartyChatState?>(null)

    /** Null outside a room, and in one on a server from before the chat. */
    public val state: StateFlow<PartyChatState?> = _state.asStateFlow()

    /** The session took a seat in this room. */
    internal fun open(room: PartyState) {
        synchronized(gate) {
            forget()
            roomId = room.id
            serversLastId = room.lastMessageId
            _state.value = if (room.lastMessageId > 0) PartyChatState(room.id, room.lastMessageId) else null
        }
        if (room.lastMessageId > 0) catchUp()
    }

    internal fun close() {
        synchronized(gate) {
            forget()
            _state.value = null
        }
    }

    /** Lines that came by themselves, or the one this phone wrote. */
    internal fun take(lines: PartyLines) {
        val missing = synchronized(gate) {
            if (lines.id != roomId) return
            val next = lines.messages.dropWhile { it.id <= lastId }
            val first = next.firstOrNull() ?: return
            (first.id != lastId + 1).also { if (!it) add(next) }
        }
        if (missing) catchUp()
    }

    /** Looks whether the [room] has lines that never arrived here. The session calls it every tick. */
    internal fun follow(room: PartyState) {
        val nowMs = monotonicMs()
        val lost = synchronized(gate) {
            if (room.id != roomId) return
            serversLastId = maxOf(serversLastId, room.lastMessageId)
            if (lastId >= serversLastId) {
                behindSinceMs = null
                return
            }
            val since = behindSinceMs ?: nowMs.also { behindSinceMs = it }
            nowMs - since >= LAG_LIMIT.inWholeMilliseconds && (failedAtMs?.let { nowMs - it >= RETRY_AFTER.inWholeMilliseconds } ?: true)
        }
        if (lost) catchUp()
    }

    /** Writes into the room [id]. */
    internal suspend fun say(id: String, text: String): SayOutcome = when (val outcome = service.say(id, text)) {
        is Outcome.Ok -> outcome.value?.let {
            take(PartyLines(id, listOf(it)))
            SayOutcome.Said
        } ?: SayOutcome.NotSeated
        is Outcome.Err -> when ((outcome.error as? AppError.Api)?.code) {
            ApiErrorCode.BadRequest -> SayOutcome.BadText
            ApiErrorCode.Busy -> SayOutcome.TooFast
            else -> SayOutcome.Unreachable
        }
    }

    private fun catchUp() {
        synchronized(gate) {
            fetchAgain = true
            if (fetching) return
            fetching = true
        }
        scope.launch {
            while (true) {
                val (room, after) = synchronized(gate) { nextFetch() } ?: break
                val outcome = service.messages(room, after)
                synchronized(gate) { if (room == roomId) takeFetched((outcome as? Outcome.Ok)?.value) }
            }
        }
    }

    // Called with the gate held, as is everything below.
    private fun nextFetch(): Pair<String, Long>? {
        val room = roomId?.takeIf { fetchAgain }
        fetchAgain = false
        if (room == null) fetching = false
        return room?.let { it to lastId }
    }

    private fun takeFetched(lines: List<PartyMessage>?) {
        behindSinceMs = null
        failedAtMs = if (lines == null) monotonicMs() else null
        if (lines != null) add(lines)
    }

    private fun add(lines: List<PartyMessage>) {
        val known = _state.value ?: PartyChatState(roomId ?: return, historyEnd = 0)
        val fresh = lines.filter { it.id > lastId }
        if (fresh.isEmpty()) return

        val all = known.lines.toMutableList()
        fresh.forEach { line ->
            line.replaces?.let { replaced -> all.removeAll { it.id == replaced } }
            all += line
        }
        lastId = fresh.last().id
        serversLastId = maxOf(serversLastId, lastId)
        _state.value = known.copy(lines = all.takeLast(KEPT))
    }

    private fun forget() {
        roomId = null
        lastId = 0
        serversLastId = 0
        behindSinceMs = null
        failedAtMs = null
        fetchAgain = false
    }

    private companion object {
        const val KEPT = 200

        // New lines are told of just before the state that counts them, so only a lag this long means that they got lost.
        val LAG_LIMIT: Duration = 1.seconds
        val RETRY_AFTER: Duration = 5.seconds
    }
}
