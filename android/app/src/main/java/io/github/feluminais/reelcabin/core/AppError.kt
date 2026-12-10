package io.github.feluminais.reelcabin.core

import io.github.feluminais.reelcabin.net.ApiErrorCode

/** Why a call failed, in the terms a screen shows. */
public sealed interface AppError {
    /**
     * No address answered in time. [nothingListens]: none even took a connection, so the server is off or gone. Otherwise
     * something answered and may only be slow.
     */
    public data class Unreachable(val nothingListens: Boolean = false) : AppError

    /** The server no longer takes this device's token. */
    public data object SignedOut : AppError

    /** Something answered with another certificate than the pinned one. */
    public data object IdentityChanged : AppError

    /** The server speaks another API version. */
    public data object VersionMismatch : AppError

    /** The server refused, with a reason. */
    public data class Api(val code: ApiErrorCode) : AppError

    /** App-private storage couldn't be read or written. */
    public data class Storage(val cause: Throwable) : AppError

    public data class Unknown(val cause: Throwable) : AppError
}
