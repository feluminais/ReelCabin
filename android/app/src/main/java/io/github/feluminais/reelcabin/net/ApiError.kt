package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
import kotlinx.coroutines.currentCoroutineContext
import kotlinx.coroutines.ensureActive
import kotlin.coroutines.cancellation.CancellationException

/** The server answered and refused, with [code] saying why. */
public class ApiException(public val code: ApiErrorCode) : Exception("The server refused: $code.")

/**
 * No address gave a usable answer in time. [nothingListens]: none even took a connection, which only a server that is
 * off or gone does. A slow one, or one that answered with something unreadable, may still be there.
 */
public class ServerUnreachableException(cause: Throwable? = null, public val nothingListens: Boolean = false) :
    Exception("The server can't be reached.", cause)

/** An address showed another certificate than the pinned one, and none passed the pin. */
public class IdentityChangedException : Exception("This server's identity changed.")

/**
 * Runs a call to [Api] and maps what it throws to the [AppError] a screen shows. A refusal of the token is
 * [AppError.SignedOut] whatever else it says. Cancellation passes through. A caller cancelled while a failure was on
 * its way back gets the cancellation, or it would show the failure of a call it has given up on.
 */
public suspend fun <T> apiCall(block: suspend () -> T): Outcome<T> =
    try {
        Outcome.Ok(block())
    } catch (e: CancellationException) {
        throw e
    } catch (e: Exception) {
        currentCoroutineContext().ensureActive()
        Outcome.Err(errorOf(e))
    }

private fun errorOf(e: Exception): AppError = when (e) {
    is ApiException -> when (e.code) {
        ApiErrorCode.Unauthorized -> AppError.SignedOut
        ApiErrorCode.VersionMismatch -> AppError.VersionMismatch
        ApiErrorCode.Unreachable -> AppError.Unreachable()
        else -> AppError.Api(e.code)
    }
    is ServerUnreachableException -> {
        Log.d(TAG, "Unreachable: ${Log.kinds(e.cause)}")
        AppError.Unreachable(e.nothingListens)
    }
    is IdentityChangedException -> AppError.IdentityChanged
    else -> {
        Log.e(TAG, "Call failed: ${Log.kinds(e)}")
        AppError.Unknown(e)
    }
}

private const val TAG = "Api"
