package io.github.feluminais.reelcabin.party

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.MemberState
import io.github.feluminais.reelcabin.net.PartyCommand
import io.github.feluminais.reelcabin.net.PartyCommandKind
import io.github.feluminais.reelcabin.net.PartyControl
import io.github.feluminais.reelcabin.net.PartyState
import io.github.feluminais.reelcabin.net.PartyStatus
import io.github.feluminais.reelcabin.player.Player
import kotlinx.coroutines.CoroutineDispatcher
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.delay
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.receiveAsFlow
import kotlinx.coroutines.flow.update
import kotlinx.coroutines.isActive
import kotlinx.coroutines.launch
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withContext
import kotlin.math.abs
import kotlin.math.max
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds

/** Open the room's file in the built-in player. */
public data class PartyOpen(val titleId: Int, val fileId: Int)

/** Where a player that joins a room opens: where the room is now, paused unless the room plays. */
public data class PartyStart(val startS: Double, val paused: Boolean)

/** Why a session couldn't be started or joined. */
public enum class PartyProblem { Unreachable, Gone, NotShared, Failed, Blocked }

/** The room as last heard, the last [notice] for the person, whether the server is out of reach, and latest [pingMs]. */
public data class PartySessionState(
    val room: PartyState,
    val notice: PartyNotice? = null,
    val outOfSync: Boolean = false,
    val pingMs: Long? = null,
)

/** How the built-in player takes its seat in a session. */
public interface PartySeat {
    /** The player the session follows, or null. */
    public val followed: StateFlow<Player?>

    /**
     * Seats [player] when the session plays [fileId]. True when it does. A player opening another file while in a
     * session leaves it, as one device plays one file at a time.
     */
    public fun attach(fileId: Int, player: Player): Boolean

    /** Where a seated [player] opens, or null when it isn't seated. */
    public fun startFor(player: Player): PartyStart?

    /** The player closed. Closing on the room's file leaves the session. */
    public fun detach(player: Player)

    /**
     * Whether a seated player's end of a file [durationS] long is the room's end too: the room has ended, or is within
     * [PartyRules.endMargin] of the end. Any other end the session sends back to where the room is.
     */
    public fun isRoomsEnd(durationS: Double): Boolean

    /**
     * The seated player while its end is the room's end too, or null. A person's skip to the end reaches the room after
     * the player has ended: this changes when it does.
     */
    public val endedWithRoom: StateFlow<Player?>
}

/**
 * This phone's seat in one watch-together room at a time. It asks for the room's file in the built-in player through
 * [opens], keeps the seated player in step through a [PartyReconciler], at every change to the room and every
 * [PartyRules.tickEvery], and sends the room a status every [PartyRules.statusEvery]. Leaving, or the room going, leaves
 * the player playing on its own.
 *
 * Only the built-in player joins: another app's player can't be driven. The tick, the wake that a change to the room
 * gives and the calls below take turns under one gate. A tick that finds it taken is skipped, and a wake waits. A server
 * that can't be reached makes the session out of sync: the player is left alone and each tick asks to rejoin. The app out
 * of sight for more than [LEAVE_IN_BACKGROUND_AFTER] leaves the session.
 *
 * Keep in step with PartySession.cs: when it reports, rejoins and ends decides how the room sees this phone.
 *
 * @param monotonicMs a clock in milliseconds that only moves forward.
 * @param wallMs the phone's Unix time in milliseconds.
 * @param main the thread the player takes commands on.
 */
public class PartySession(
    private val service: PartyService,
    private val scope: CoroutineScope,
    private val monotonicMs: () -> Long,
    private val wallMs: () -> Long,
    private val main: CoroutineDispatcher,
) : PartySeat {
    private val gate = Mutex()

    // Guarded by gate.
    private var id: String? = null
    private var reconciler = PartyReconciler()
    private var ticker: Job? = null
    private var reported: MemberState? = null
    private var reportedAtMs = 0L
    private var noticeControl: PartyControl? = null
    private var requested: Int? = null
    private var rewoundAtMs: Long? = null
    private var seen: Seen? = null

    // The room the player last followed.
    private var followedRoom: PartyState? = null

    // The player a person skipped to the end of the file, while it stays there.
    private var personEnd: Player? = null

    @Volatile
    private var clock = ServerClock(monotonicMs, wallMs)

    // The newest state the server sent by itself, whichever room it is of: one can come before the join it follows is
    // answered.
    @Volatile
    private var pushedRoom: PartyState? = null

    // The seated player, the background timer and when the app went out of sight, taken and read from the main thread
    // and the ticks.
    private val seatGate = Any()
    private var seat: Seat? = null
    private var background: Job? = null
    private var backgroundAtMs: Long? = null

    private val _state = MutableStateFlow<PartySessionState?>(null)

    /** The session, or null outside one. */
    public val state: StateFlow<PartySessionState?> = _state.asStateFlow()

    private val _blocked = Channel<Unit>(Channel.CONFLATED)

    internal val blocked: Flow<Unit> = _blocked.receiveAsFlow()

    private val _followed = MutableStateFlow<Player?>(null)
    override val followed: StateFlow<Player?> = _followed.asStateFlow()

    // Set with the gate held.
    private val _endedWithRoom = MutableStateFlow<Player?>(null)
    override val endedWithRoom: StateFlow<Player?> = _endedWithRoom.asStateFlow()

    // The newest only: an older file to open is moot once the room has moved on.
    private val _opens = Channel<PartyOpen>(Channel.CONFLATED)

    /** Files to open in the built-in player, for the room. */
    public val opens: Flow<PartyOpen> = _opens.receiveAsFlow()

    init {
        scope.launch {
            service.news.collect { news ->
                if (news is PartyNews.State) {
                    val known = pushedRoom
                    if (known == null || known.id != news.room.id || news.room.seq > known.seq) pushedRoom = news.room
                }
                wake(fetch = news is PartyNews.Changed)
            }
        }
    }

    /** Opens a room on the file with this phone as host, paused until Start. Null, or why it couldn't. */
    public suspend fun start(fileId: Int): PartyProblem? = enter(PartyProblem.NotShared) { service.create(fileId) }

    /** Seats this phone in the room, leaving any other, and opens its file where the room is. Null, or why it couldn't. */
    public suspend fun join(id: String): PartyProblem? = enter(PartyProblem.Gone) { service.join(id) }

    /** Sends the host's Start, Continue or Next. */
    public suspend fun send(kind: PartyCommandKind) {
        require(kind in HOST_COMMANDS) { "Play, pause and seek come from the player." }
        gate.withLock {
            val id = id ?: return
            val now = _state.value ?: return
            if (!now.outOfSync) askAndFollow { service.command(id, PartyCommand(kind, null, now.room.seq)) }
        }
    }

    public suspend fun setControl(control: PartyControl) {
        gate.withLock {
            val id = id ?: return
            if (_state.value?.outOfSync == false) ask { service.setControl(id, control) }
        }
    }

    /** Leaves the room. The player plays on. */
    public suspend fun leave() {
        gate.withLock { leaveCore() }
    }

    /**
     * The app went out of sight: past [LEAVE_IN_BACKGROUND_AFTER] the session is left and the player paused. A timer
     * counts it while the phone is awake. Asleep, or with the app frozen, [onForeground] finds the time gone by.
     */
    public fun onBackground() {
        synchronized(seatGate) {
            background?.cancel()
            backgroundAtMs = monotonicMs()
            background = scope.launch {
                delay(LEAVE_IN_BACKGROUND_AFTER)
                leaveInBackground()
            }
        }
    }

    public fun onForeground() {
        val away = synchronized(seatGate) {
            background?.cancel()
            background = null
            backgroundAtMs?.let { monotonicMs() - it }.also { backgroundAtMs = null }
        }
        if (away != null && away >= LEAVE_IN_BACKGROUND_AFTER.inWholeMilliseconds) scope.launch { leaveInBackground() }
    }

    override fun attach(fileId: Int, player: Player): Boolean {
        val room = _state.value?.room ?: return false
        if (fileId != room.fileId) {
            scope.launch { leave() }
            return false
        }
        synchronized(seatGate) { seat = Seat(fileId, player) }
        _followed.value = player
        return true
    }

    override fun startFor(player: Player): PartyStart? {
        if (synchronized(seatGate) { seat?.player } !== player) return null
        val room = _state.value?.room ?: return null
        return PartyStart(max(0.0, PartyReconciler.expectedS(room, clock.nowMs)), paused = !room.playing)
    }

    override fun detach(player: Player) {
        val left = synchronized(seatGate) {
            val seated = seat?.takeIf { it.player === player } ?: return
            seat = null
            seated
        }
        _followed.value = null
        // A player on a file the room has moved from is on its way out. One on the room's file closed.
        if (left.fileId == _state.value?.room?.fileId) scope.launch { leave() }
    }

    override fun isRoomsEnd(durationS: Double): Boolean {
        val room = _state.value?.room ?: return true
        return isRoomsEnd(room, durationS)
    }

    private fun isRoomsEnd(room: PartyState, durationS: Double): Boolean =
        room.ended || durationS - PartyReconciler.expectedS(room, clock.nowMs) <= PartyRules.endMargin.inWholeMilliseconds / MS_PER_S

    private suspend fun enter(missing: PartyProblem, call: suspend () -> Outcome<PartyState?>): PartyProblem? = gate.withLock {
        leaveCore()
        val fresh = ServerClock(monotonicMs, wallMs)
        val sent = monotonicMs()
        val room = when (val outcome = call()) {
            is Outcome.Err -> return@withLock problemOf(outcome.error)
            is Outcome.Ok -> outcome.value ?: return@withLock missing
        }
        if (room.blocked) return@withLock PartyProblem.Blocked
        if (room.you < 0) return@withLock missing
        fresh.sample(sent, monotonicMs(), room.nowMs)
        clock = fresh
        id = room.id
        reconciler = PartyReconciler()
        reported = null
        followedRoom = null
        _state.value = PartySessionState(room, pingMs = fresh.lastTripMs)
        takePushed()
        requested = room.fileId
        _opens.trySend(PartyOpen(room.titleId, room.fileId))
        ticker = scope.launch {
            while (isActive) {
                delay(PartyRules.tickEvery)
                tick()
            }
        }
        null
    }

    private suspend fun tick() {
        if (!gate.tryLock()) return
        try {
            follow()
        } finally {
            gate.unlock()
        }
    }

    // Unlike a tick it waits its turn: it knows of a change that whatever holds the gate may not.
    private suspend fun wake(fetch: Boolean) {
        gate.withLock {
            val id = id ?: return
            takePushed()
            if (fetch && _state.value?.outOfSync == false && !ask { service.get(id) }) return

            // A change to the members alone asks nothing of the player.
            if (_state.value?.outOfSync == true || !isFollowed()) follow()
        }
    }

    // Called with the gate held. For a call that a person made: what the room says to it reaches the player at once.
    private suspend fun askAndFollow(call: suspend () -> Outcome<PartyState?>) {
        if (ask(call) && !isFollowed()) follow()
    }

    private fun isFollowed(): Boolean {
        val room = _state.value?.room ?: return false
        return followedRoom?.samePlayback(room) == true
    }

    // Called with the gate held. A step's own requests can bring a room newer than the one it went by, which gets a step
    // too. One is enough: a room that keeps changing wakes the session each time.
    private suspend fun follow() {
        if (step() && !isFollowed()) step()
    }

    // Called with the gate held. False when the session ended or is out of step with the server.
    private suspend fun step(): Boolean {
        val id = id ?: return false
        val now = _state.value ?: return false
        if (now.outOfSync) return rejoin(id)

        val room = now.room
        followedRoom = room
        val seated = synchronized(seatGate) { seat }
        if (seated?.fileId != room.fileId && requested != room.fileId) {
            requested = room.fileId
            _opens.trySend(PartyOpen(room.titleId, room.fileId))
        }
        val player = seated?.takeIf { it.fileId == room.fileId }?.player
        val snapshot = player?.let { snapshotOf(it, room) }

        for (action in reconciler.step(room, snapshot, clock.nowMs)) {
            if (!run(id, action, player)) return false
        }
        return report(id, reconciler.reported, snapshot?.positionS)
    }

    /**
     * Called with the gate held. What the player shows, or null until it has opened the file. Its end of the file is
     * told to the reconciler once, when the room has ended or is within [PartyRules.endMargin] of it too. A person who
     * skipped to the end, seen as a jump, is the reconciler's like any seek. Any other end the room is nowhere near, as
     * from a stream cut short or a file opened past its end, is no person's move: the player goes back to where the room
     * is, at most once per [PartyRules.seekGap], and shows nothing meanwhile.
     */
    private suspend fun snapshotOf(player: Player, room: PartyState): PlayerSnapshot? {
        val now = player.state.value
        if (now.failed || now.durationS <= 0) {
            // Nothing to compare the player's next place with: it may come back anywhere.
            seen = null
            return null
        }
        val nowMs = monotonicMs()
        val jumped = seen?.let { it.player === player && abs(now.positionS - it.predictedS(nowMs)) > DRIFT_LIMIT_S } == true
        if (!now.ended) personEnd = null else if (jumped) personEnd = player
        val roomsEnd = now.ended && isRoomsEnd(room, now.durationS)
        if (now.ended && !roomsEnd && personEnd !== player) {
            _endedWithRoom.value = null
            seen = null
            if (rewoundAtMs?.let { nowMs - it < PartyRules.seekGap.inWholeMilliseconds } != true) {
                rewoundAtMs = nowMs
                val expectedS = PartyReconciler.expectedS(room, clock.nowMs)
                toPlayer(player) { it.seek(max(0.0, expectedS)) }
            }
            return null
        }
        // A person's skip goes to the room first, as a seek. The reconciler hears of the end once the room is there too.
        if (roomsEnd && _endedWithRoom.value !== player) reconciler.playerEnded()
        _endedWithRoom.value = player.takeIf { roomsEnd }
        seen = Seen(player, now.positionS, now.playing, nowMs)
        return PlayerSnapshot(now.playing, now.positionS)
    }

    // Called with the gate held. The reconciler starts afresh: whatever the player did meanwhile was nobody's command.
    private suspend fun rejoin(id: String): Boolean {
        if (!ask { service.join(id) }) return false
        _state.update { it?.copy(outOfSync = false) }
        reconciler = PartyReconciler()
        reported = null
        followedRoom = null
        return true
    }

    // Called with the gate held. False when the session ended or lost the server.
    private suspend fun run(id: String, action: PartyAction, player: Player?): Boolean {
        when (action) {
            PartyAction.Play -> toPlayer(player) { it.play() }
            PartyAction.Pause -> toPlayer(player) { it.pause() }
            is PartyAction.Seek -> toPlayer(player) { it.seek(action.positionS) }
            is PartyAction.Send -> return ask { service.command(id, action.command) }
            is PartyAction.Notice -> {
                noticeControl = _state.value?.room?.control
                _state.update { it?.copy(notice = action.notice) }
            }
        }
        return true
    }

    // Called with the gate held. Silent members are dropped, so the status goes out every StatusEvery whatever happens.
    // False when the session ended or lost the server.
    private suspend fun report(id: String, state: MemberState, positionS: Double?): Boolean {
        val nowMs = monotonicMs()
        if (state == reported && nowMs - reportedAtMs < PartyRules.statusEvery.inWholeMilliseconds) return true
        reported = state
        reportedAtMs = nowMs
        return ask { service.report(id, PartyStatus(state, positionS)) }
    }

    /**
     * Called with the gate held. Takes a reply in: the clock learns from it and it becomes the room unless it is older.
     * A room that is gone, or that this phone is no longer in, ends the session. A server that can't be reached makes it
     * out of sync.
     *
     * @return whether the session goes on in step.
     */
    private suspend fun ask(call: suspend () -> Outcome<PartyState?>): Boolean {
        val sent = monotonicMs()
        val reply = when (val outcome = call()) {
            is Outcome.Err -> {
                if (outcome.error is AppError.Unreachable) {
                    _state.update { it?.copy(outOfSync = true) }
                } else {
                    Log.w(TAG, "A request was refused: ${outcome.error.javaClass.simpleName}")
                    end()
                }
                return false
            }
            is Outcome.Ok -> outcome.value
        }
        if (reply?.blocked == true) {
            toPlayer(synchronized(seatGate) { seat?.player }, Player::pause)
            _opens.tryReceive()
            _blocked.trySend(Unit)
            end()
            return false
        }
        if (reply == null || reply.you < 0) {
            end()
            return false
        }

        clock.sample(sent, monotonicMs(), reply.nowMs)
        takeIn(reply)
        return _state.value != null
    }

    // Called with the gate held. A state that came by itself says nothing of the clock: how long it was on its way is
    // unknown.
    private fun takePushed() {
        val room = pushedRoom ?: return
        if (room.id == id && _state.value?.outOfSync == false) takeIn(room)
    }

    // Called with the gate held. Makes it the session's room, unless that is newer.
    private fun takeIn(reply: PartyState) {
        val current = _state.value ?: return
        if (reply.seq < current.room.seq) {
            _state.value = current.copy(pingMs = clock.lastTripMs)
            return
        }
        val notice = current.notice.takeIf {
            reply.control == noticeControl && restricted(reply) == restricted(current.room)
        }
        _state.value = current.copy(room = reply, notice = notice, pingMs = clock.lastTripMs)
    }

    private suspend fun leaveInBackground() {
        gate.withLock {
            if (id == null) return
            val player = synchronized(seatGate) { seat?.player }
            leaveCore()
            // Out of sight, the player waits for the viewer, as it does when the phone is locked alone.
            if (player != null) withContext(main) { player.pause() }
        }
    }

    // Called with the gate held. The room lets a member who couldn't say goodbye go by itself.
    private suspend fun leaveCore() {
        val id = id ?: return
        end()
        service.leave(id)
    }

    // Called with the gate held. Ends the session here and leaves the player as it is.
    private fun end() {
        ticker?.cancel()
        ticker = null
        id = null
        requested = null
        reported = null
        followedRoom = null
        _endedWithRoom.value = null
        rewoundAtMs = null
        seen = null
        personEnd = null
        synchronized(seatGate) { seat = null }
        _followed.value = null
        _state.value = null
    }

    private suspend fun toPlayer(player: Player?, command: (Player) -> Unit) {
        if (player != null) withContext(main) { command(player) }
    }

    private fun restricted(room: PartyState): Boolean = room.members.any { it.id == room.you && it.playbackRestricted }

    private class Seat(val fileId: Int, val player: Player)

    /** Where the session last saw [player], at [atMs] on the monotonic clock. */
    private class Seen(val player: Player, val positionS: Double, val playing: Boolean, val atMs: Long) {
        fun predictedS(nowMs: Long): Double = if (playing) positionS + (nowMs - atMs) / MS_PER_S else positionS
    }

    public companion object {
        /** How long the app may be out of sight before it leaves the session. */
        public val LEAVE_IN_BACKGROUND_AFTER: Duration = 15.seconds

        private const val TAG = "Party"
        private const val MS_PER_S = 1000.0
        private val DRIFT_LIMIT_S = PartyRules.driftLimit.inWholeMilliseconds / MS_PER_S
        private val HOST_COMMANDS = setOf(PartyCommandKind.Start, PartyCommandKind.Continue, PartyCommandKind.Next)

        private fun problemOf(error: AppError): PartyProblem =
            if (error is AppError.Unreachable) PartyProblem.Unreachable else PartyProblem.Failed
    }
}
