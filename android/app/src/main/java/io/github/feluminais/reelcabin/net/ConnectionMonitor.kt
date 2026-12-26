package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import kotlinx.coroutines.CoroutineStart
import kotlinx.coroutines.Job
import kotlinx.coroutines.channels.Channel
import kotlinx.coroutines.coroutineScope
import kotlinx.coroutines.flow.Flow
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.distinctUntilChanged
import kotlinx.coroutines.flow.flowOf
import kotlinx.coroutines.launch
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.time.Duration
import kotlin.time.Duration.Companion.seconds
import kotlin.time.TimeMark
import kotlin.time.TimeSource

public enum class ConnectionState {
    Connecting,
    Connected,
    Unreachable,
    SignedOut,
    IdentityChanged,
    VersionMismatch,
    ;

    /** Trying again can't help: the state holds until [ConnectionMonitor.retry]. */
    public val isFinal: Boolean
        get() = this == SignedOut || this == IdentityChanged || this == VersionMismatch
}

/**
 * Holds the one events connection and says what state the link to the server is in. A sign-out, a new certificate or
 * a version mismatch waits for [retry]. Anything else retries by itself, waiting twice as long each time up to 30 s.
 *
 * A connection that was up and drops goes back to Connecting and tries again at once, without a wait: a phone that
 * slept, or switched networks, loses its connection without the server being gone, and the next try is usually
 * answered. Only when that try fails is the server Unreachable. One quiet try per [QUIET_RETRY_GAP], so a server that
 * keeps dropping the connection is asked no harder than the back-off allows.
 *
 * Keep in step with ConnectionMonitor.cs: which states are final, the waits between tries and what clears them decide
 * how soon a viewer is back and how hard a dead server is asked. The quiet try is this app's alone so far.
 *
 * @param time the clock that decides whether a connection lasted. A test passes its scheduler's.
 */
public class ConnectionMonitor(private val api: Api, private val time: TimeSource = TimeSource.Monotonic) {
    private val gate = Any()

    private val _state = MutableStateFlow(ConnectionState.Connecting)
    public val state: StateFlow<ConnectionState> = _state.asStateFlow()

    // Held up for a slow collector rather than dropped: a later event can depend on an earlier one.
    private val _events = MutableSharedFlow<ServerEvent>(extraBufferCapacity = EVENT_BUFFER)

    /** The server's events. A device gets one connection, so this is the only way to hear them. */
    public val events: SharedFlow<ServerEvent> = _events.asSharedFlow()

    private val _serverVersion = MutableStateFlow<Int?>(null)

    /** The API version the server last gave, or null before it has answered: it says which side is behind. */
    public val serverVersion: StateFlow<Int?> = _serverVersion.asStateFlow()

    private val retries = Channel<Unit>(Channel.CONFLATED)
    private var holding: Job? = null

    // Set under the gate when a connection that was up drops, for the loop to try again without waiting.
    private var retryNow = false
    private var lastQuietRetry: TimeMark? = null

    /**
     * Watches the connection until the caller's scope ends. While it isn't [needed] nothing is open and nothing is
     * tried. The state is Connecting then, as before a first try, so what was missed is read once the server answers.
     */
    public suspend fun run(needed: Flow<Boolean> = flowOf(true)) {
        needed.distinctUntilChanged().collectLatest { if (it) watch() else rest() }
    }

    private fun rest() {
        synchronized(gate) {
            retryNow = false
            if (!_state.value.isFinal) _state.value = ConnectionState.Connecting
        }
        Log.d(TAG, "Not needed for now")
    }

    private suspend fun watch() {
        var wait = FIRST_WAIT
        while (true) {
            val started = time.markNow()
            hold()

            // Only a connection that lasted clears the back-off: two connections ending each other connect every time.
            if (started.elapsedNow() >= LONGEST_WAIT) wait = FIRST_WAIT

            val quiet = synchronized(gate) { retryNow.also { retryNow = false } }
            if (quiet) {
                Log.d(TAG, "Dropped; trying again at once")
                continue
            }
            val retried = waitForRetry(if (_state.value.isFinal) Duration.INFINITE else wait)
            wait = if (retried) FIRST_WAIT else minOf(wait * 2, LONGEST_WAIT)
        }
    }

    /** Tries again now, unless a connection is up or on its way. */
    public fun retry() {
        synchronized(gate) {
            val now = _state.value
            if (now == ConnectionState.Connected || now == ConnectionState.Connecting) return
            _state.value = ConnectionState.Connecting
        }
        retries.trySend(Unit)
    }

    /**
     * What a request found out. A refused token, a changed certificate or another version ends the connection and
     * holds. A server where nothing listens ends the connection, as a dropped one does: the events connection may be
     * dead without having said so, and the next try shows whether the server is there. A request that timed out says
     * nothing about the connection, which notices a slow or silent server by itself.
     *
     * Keep in step with ConnectionMonitor.Report in ConnectionMonitor.cs and the one call to it in ApiClient.cs.
     */
    public fun report(error: AppError) {
        when (error) {
            AppError.SignedOut -> move(ConnectionState.SignedOut)
            AppError.IdentityChanged -> move(ConnectionState.IdentityChanged)
            AppError.VersionMismatch -> move(ConnectionState.VersionMismatch)
            is AppError.Unreachable -> if (error.nothingListens) move(ConnectionState.Unreachable)
            else -> Unit
        }
    }

    /** One try: returns when the connection has ended or couldn't be made, or at once from a final state. */
    private suspend fun hold() {
        coroutineScope {
            val listening = launch(start = CoroutineStart.LAZY) { listen() }
            // Set under the gate with the check: a request can reach a final state just before a try, and a connection
            // opened in that state could neither change it nor be ended by it.
            synchronized(gate) {
                if (_state.value.isFinal) {
                    listening.cancel()
                    return@coroutineScope
                }
                holding = listening
            }
            try {
                listening.join()
            } finally {
                synchronized(gate) { holding = null }
            }
        }
    }

    private suspend fun listen() {
        when (val ping = apiCall { api.get<PingReply>(PING) }) {
            is Outcome.Err -> {
                move(stateFor(ping.error))
                return
            }
            is Outcome.Ok -> {
                _serverVersion.value = ping.value.version
                if (ping.value.version != API_VERSION) {
                    move(ConnectionState.VersionMismatch)
                    return
                }
            }
        }

        val listened = apiCall {
            api.events(onOpen = { move(ConnectionState.Connected) }).collect { event ->
                if (event.name == SIGNED_OUT_EVENT) move(ConnectionState.SignedOut) else _events.emit(event)
            }
        }
        // The stream ended on its own, or failed. A final state reached meanwhile stays: move leaves it alone.
        val ended = if (listened is Outcome.Err) stateFor(listened.error) else ConnectionState.Unreachable
        val why = if (listened is Outcome.Err) listened.error::class.simpleName else "closed by the server or gone quiet"
        Log.d(TAG, "Events ended: $why")
        move(ended)
    }

    /** @return whether [retry] ended the wait. */
    private suspend fun waitForRetry(wait: Duration): Boolean =
        if (wait.isInfinite()) {
            retries.receive()
            true
        } else {
            withTimeoutOrNull(wait) { retries.receive() } != null
        }

    private fun move(next: ConnectionState) {
        synchronized(gate) {
            val now = _state.value
            if (now == next || now.isFinal) return
            _state.value = if (now == ConnectionState.Connected && next == ConnectionState.Unreachable && quietRetryAllowed()) {
                retryNow = true
                ConnectionState.Connecting
            } else {
                next
            }
            Log.d(TAG, "Now ${_state.value}")
            // Ends a connection that may be dead without having said so. The next try shows whether the server is there.
            if (next != ConnectionState.Connected) holding?.cancel()
        }
    }

    // Under the gate.
    private fun quietRetryAllowed(): Boolean {
        val last = lastQuietRetry
        if (last != null && last.elapsedNow() < QUIET_RETRY_GAP) return false
        lastQuietRetry = time.markNow()
        return true
    }

    private fun stateFor(error: AppError): ConnectionState = when (error) {
        AppError.SignedOut -> ConnectionState.SignedOut
        AppError.IdentityChanged -> ConnectionState.IdentityChanged
        AppError.VersionMismatch -> ConnectionState.VersionMismatch
        else -> ConnectionState.Unreachable
    }

    public companion object {
        /** Keep in step with ApiVersion.Current in ApiError.cs: the version this client speaks. */
        public const val API_VERSION: Int = 1

        private const val TAG = "Connection"
        private const val PING = "ping"
        private const val SIGNED_OUT_EVENT = "signed-out"
        private const val EVENT_BUFFER = 64
        private val FIRST_WAIT = 1.seconds
        private val LONGEST_WAIT = 30.seconds
        private val QUIET_RETRY_GAP = 30.seconds
    }
}
