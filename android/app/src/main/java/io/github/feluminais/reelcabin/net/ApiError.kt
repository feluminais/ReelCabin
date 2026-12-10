package io.github.feluminais.reelcabin.net

import io.github.feluminais.reelcabin.core.AppError
import io.github.feluminais.reelcabin.core.Log
import io.github.feluminais.reelcabin.core.Outcome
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
 * [AppError.SignedOut] whatever else it says. Cancellation passes through.
 */
public suspend fun <T> apiCall(block: suspend () -> T): Outcome<T> =
    try {
        Outcome.Ok(block())
    } catch (e: CancellationException) {
        throw e
    } catch (e: ApiException) {
        Outcome.Err(
            when (e.code) {
                ApiErrorCode.Unauthorized -> AppError.SignedOut
                ApiErrorCode.VersionMismatch -> AppError.VersionMismatch
                ApiErrorCode.Unreachable -> AppError.Unreachable()
                else -> AppError.Api(e.code)
            },
        )
    } catch (e: ServerUnreachableException) {
        Log.d(TAG, "Unreachable: ${Log.kinds(e.cause)}")
        Outcome.Err(AppError.Unreachable(e.nothingListens))
    } catch (_: IdentityChangedException) {
        Outcome.Err(AppError.IdentityChanged)
    } catch (e: Exception) {
        Log.e(TAG, "Call failed: ${Log.kinds(e)}")
        Outcome.Err(AppError.Unknown(e))
    }

private const val TAG = "Api"
