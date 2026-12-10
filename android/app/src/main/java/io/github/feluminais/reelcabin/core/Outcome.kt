package io.github.feluminais.reelcabin.core

import java.io.IOException
import kotlin.coroutines.cancellation.CancellationException

/** What a call that can fail gives back. Errors cross layers as values, so a view model matches instead of catching. */
public sealed interface Outcome<out T> {
    public data class Ok<out T>(val value: T) : Outcome<T>

    public data class Err(val error: AppError) : Outcome<Nothing>
}

/**
 * Runs work on app-private storage. A failure to read or write is [AppError.Storage]. Anything else is
 * [AppError.Unknown]. Cancellation passes through.
 */
public suspend fun <T> ioCall(block: suspend () -> T): Outcome<T> =
    try {
        Outcome.Ok(block())
    } catch (e: CancellationException) {
        throw e
    } catch (e: IOException) {
        Log.w(STORAGE_TAG, "Storage failed: ${Log.kinds(e)}")
        Outcome.Err(AppError.Storage(e))
    } catch (e: SecurityException) {
        Log.w(STORAGE_TAG, "Storage refused: ${Log.kinds(e)}")
        Outcome.Err(AppError.Storage(e))
    } catch (e: Exception) {
        Log.e(STORAGE_TAG, "Storage failed: ${Log.kinds(e)}")
        Outcome.Err(AppError.Unknown(e))
    }

private const val STORAGE_TAG = "Storage"
