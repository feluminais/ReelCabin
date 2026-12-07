package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.connect.Account
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.downloads.StoredDownloads
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.ConnectionMonitor
import io.github.feluminais.reelcabin.net.ConnectionState
import io.github.feluminais.reelcabin.net.apiCall
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.async
import kotlinx.coroutines.flow.MutableStateFlow
import kotlinx.coroutines.flow.StateFlow
import kotlinx.coroutines.flow.asStateFlow
import kotlinx.coroutines.sync.Mutex
import kotlinx.coroutines.sync.withLock
import kotlinx.coroutines.withTimeoutOrNull
import kotlin.time.Duration.Companion.seconds

/** How far signing out on this phone has got. [SignedOut] is the end of the session: Connect comes next. */
public enum class SignOutProgress { SignedIn, SigningOut, SignedOut }

/**
 * Ends this phone's session: the server is told when it can still hear it, then the token and the saved connection go,
 * so the next screen is Connect. A server that can't be told keeps its side of the session, which its owner can end.
 *
 * Signing out from Settings deletes the downloads too, once the token is gone; the screen asks first. Sign in from the
 * screen the server's sign-out leads to keeps them, locked for the same account.
 *
 * It runs in [scope], the session's, so a screen that is left meanwhile can't stop it half-way. Its [progress] lives as
 * long as the session, so whoever shows the pages hears that it ended even if the screen that asked is gone.
 *
 * Keep in step with ViewerAccount.SignOutAsync in ViewerAccount.cs: which states skip telling the server.
 */
public class SignOut(
    private val api: Api,
    private val monitor: ConnectionMonitor,
    private val account: Account,
    private val downloads: StoredDownloads,
    private val scope: CoroutineScope,
    private val beforeSignOut: (suspend () -> Unit)? = null,
    private val onSignedOut: (suspend () -> Unit)? = null,
) {
    private val gate = Mutex()
    private val _progress = MutableStateFlow(SignOutProgress.SignedIn)
    public val progress: StateFlow<SignOutProgress> = _progress.asStateFlow()

    public suspend operator fun invoke(deleteDownloads: Boolean = false): Outcome<Unit> = scope.async { once(deleteDownloads) }.await()

    // A second ask waits for the first, then finds it done.
    private suspend fun once(deleteDownloads: Boolean): Outcome<Unit> = gate.withLock {
        if (_progress.value == SignOutProgress.SignedOut) return@withLock Outcome.Ok(Unit)
        // Set before the server hears it: the server's own signed-out event can arrive before its answer.
        _progress.value = SignOutProgress.SigningOut
        try {
            // Signed out already, or behind another certificate or version: nothing it says can reach this session.
            if (!monitor.state.value.isFinal) {
                if (monitor.state.value != ConnectionState.Unreachable && beforeSignOut != null) {
                    withTimeoutOrNull(BEFORE_SIGN_OUT_LIMIT) { beforeSignOut.invoke() }
                }
                val told = apiCall { api.send<Unit>("POST", SIGN_OUT) }
                if (told is Outcome.Err) Log.w(TAG, "The server wasn't told: ${told.error.javaClass.simpleName}")
            }
            val signedOut = account.signOut()
            if (signedOut is Outcome.Ok) {
                // Signed out even when a file stays: its row stays too, so the next account to sign in is asked to delete it.
                if (deleteDownloads && downloads.removeAll() is Outcome.Err) Log.w(TAG, "A download couldn't be deleted.")
                onSignedOut?.invoke()
                _progress.value = SignOutProgress.SignedOut
            }
            signedOut
        } finally {
            if (_progress.value == SignOutProgress.SigningOut) _progress.value = SignOutProgress.SignedIn
        }
    }

    private companion object {
        const val TAG = "SignOut"
        const val SIGN_OUT = "sign-out"
        val BEFORE_SIGN_OUT_LIMIT = 3.seconds
    }
}
