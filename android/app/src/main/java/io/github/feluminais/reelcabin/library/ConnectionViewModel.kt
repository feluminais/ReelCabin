package io.github.feluminais.reelcabin.library

import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.viewModelScope
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.ConnectionState
import kotlinx.coroutines.flow.MutableSharedFlow
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.SharedFlow
import kotlinx.coroutines.flow.SharingStarted
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asSharedFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.flow.combine
import kotlinx.coroutines.flow.map
import kotlinx.coroutines.flow.stateIn
import kotlinx.coroutines.launch

/** The link to the server as the status icon shows it. The pages stay usable whatever it is. */
public enum class Link { Connected, Connecting, Unreachable }

/** Why the pages are replaced, each with what the viewer can do. */
public enum class Lost { SignedOut, IdentityChanged, ServerBehind, PhoneBehind }

public sealed interface Frame {
    public data object Pages : Frame

    /** [retrying]: a retry is on its way, and the screen stays until it is answered. */
    public data class Covered(val lost: Lost, val retrying: Boolean) : Frame

    /** Signed out on this phone, from any screen: Connect comes next. */
    public data object Left : Frame
}

public sealed interface ConnectionEvent {
    /** App-private storage refused, so the phone is still signed in. */
    public data object SignOutFailed : ConnectionEvent
}

/** What the connection lets the library screens show, and the ways out of a connection that holds. */
public class ConnectionViewModel(private val monitor: ConnectionMonitor, private val signOut: SignOut) : ViewModel() {
    private val _frame = MutableStateFlow<Frame>(Frame.Pages)
    public val frame: StateFlow<Frame> = _frame.asStateFlow()

    /** How the link is now. A state that replaces the pages counts as Unreachable. */
    public val link: StateFlow<Link> = monitor.state
        .map(::linkOf)
        .stateIn(viewModelScope, SharingStarted.Eagerly, linkOf(monitor.state.value))

    private val _events = MutableSharedFlow<ConnectionEvent>(extraBufferCapacity = 1)
    public val events: SharedFlow<ConnectionEvent> = _events.asSharedFlow()

    private var leaving = false

    init {
        viewModelScope.launch {
            combine(monitor.state, monitor.serverVersion, signOut.progress, ::Triple).collect { (state, version, progress) ->
                _frame.value = frameAfter(_frame.value, state, version, progress)
            }
        }
    }

    public fun onRetry() {
        monitor.retry()
    }

    public fun onSignOut() {
        if (leaving) return
        leaving = true
        viewModelScope.launch {
            // Success shows as Frame.Left, which outlives any screen.
            if (signOut() is Outcome.Err) _events.tryEmit(ConnectionEvent.SignOutFailed)
            leaving = false
        }
    }

    public companion object {
        public fun factory(monitor: ConnectionMonitor, signOut: SignOut): ViewModelProvider.Factory = viewModelFactory {
            initializer { ConnectionViewModel(monitor, signOut) }
        }
    }
}

internal fun linkOf(state: ConnectionState): Link = when (state) {
    ConnectionState.Connected -> Link.Connected
    ConnectionState.Connecting -> Link.Connecting
    else -> Link.Unreachable
}

/**
 * The frame for [state], given the one before. A state that waits for the viewer replaces the pages, and stays through
 * a retry until the next state arrives. Any other leaves the pages, with the link shown by [linkOf].
 *
 * While this phone signs out, the frame stays as it was: the server ends the session as it takes the sign-out, and its
 * signed-out event can arrive before its answer. Once signed out, nothing else counts.
 *
 * Keep in step with ConnectionPanelViewModel.Sync in ConnectionPanelViewModel.cs: which states cover the pages, and
 * that a cover lasts through a retry.
 */
internal fun frameAfter(
    previous: Frame,
    state: ConnectionState,
    serverVersion: Int?,
    signOut: SignOutProgress = SignOutProgress.SignedIn,
): Frame = when {
    signOut == SignOutProgress.SignedOut -> Frame.Left
    signOut == SignOutProgress.SigningOut || previous == Frame.Left -> previous
    else -> frameFor(previous, state, serverVersion)
}

private fun frameFor(previous: Frame, state: ConnectionState, serverVersion: Int?): Frame = when (state) {
    ConnectionState.Connected, ConnectionState.Unreachable -> Frame.Pages
    ConnectionState.Connecting -> when (previous) {
        is Frame.Covered -> previous.copy(retrying = true)
        Frame.Pages, Frame.Left -> previous
    }
    ConnectionState.SignedOut -> Frame.Covered(Lost.SignedOut, retrying = false)
    ConnectionState.IdentityChanged -> Frame.Covered(Lost.IdentityChanged, retrying = false)
    ConnectionState.VersionMismatch -> {
        val behind = if (serverVersion != null && serverVersion < ConnectionMonitor.API_VERSION) Lost.ServerBehind else Lost.PhoneBehind
        Frame.Covered(behind, retrying = false)
    }
}
