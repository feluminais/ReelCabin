package io.github.feluminais.reelcabin.downloads

import io.github.feluminais.reelcabin.core.Outcome
import io.github.feluminais.reelcabin.net.Api
import io.github.feluminais.reelcabin.net.TitleDetailsView
import java.io.File

/** Whose downloads they are: one account on the server with this certificate's [fingerprint]. */
public data class Owner(val account: String, val fingerprint: String) {
    public fun same(other: Owner): Boolean = account == other.account && fingerprint.equals(other.fingerprint, ignoreCase = true)

    internal fun owns(row: Download): Boolean = same(Owner(row.account, row.fingerprint))
}

/** The server a download comes from, and who asks for it. */
public class DownloadSource(public val api: Api, private val ownerProvider: () -> Owner) {
    public constructor(api: Api, owner: Owner) : this(api, { owner })

    public val owner: Owner
        get() = ownerProvider()
}

/**
 * A downloaded video that may play, with the subtitle files kept beside it. [positionS], [durationS] and [watched] are
 * the place saved with the download, from the title's details as they were last kept. [creditsStartS] is where the closing
 * credits start, and [version] the server's stamp of the file, both from when it was queued.
 */
public data class LocalVideo(
    val file: File,
    val title: String,
    val episodeLabel: String?,
    val subtitles: List<File>,
    val positionS: Double = 0.0,
    val durationS: Double = 0.0,
    val watched: Boolean = false,
    val creditsStartS: Double? = null,
    val version: String? = null,
)

/** Finds a file on the phone, so it plays from there with no connection. */
public fun interface LocalDownloads {
    /** Reads the disk. */
    public fun local(fileId: Int): LocalVideo?
}

/**
 * Keeps the place saved with a downloaded file as new as the server's, so the file starts offline where it was last
 * watched. Each call does nothing for a file or title that isn't downloaded, and a place that can't be saved is skipped.
 */
public interface KeptPlaces {
    /** Whether [fileId] is kept on this phone and needs its saved place kept in step with the server. */
    public fun has(fileId: Int): Boolean = false

    /** The server took or gave this place for [fileId]. A null [positionS] or [watched], or a [durationS] of 0, keeps what is saved. */
    public suspend fun rememberPlace(fileId: Int, positionS: Double?, durationS: Double, watched: Boolean?)

    /** The server gave these details of a title. */
    public suspend fun rememberTitle(details: TitleDetailsView)

    public companion object {
        /** Keeps nothing. */
        public val None: KeptPlaces = object : KeptPlaces {
            override suspend fun rememberPlace(fileId: Int, positionS: Double?, durationS: Double, watched: Boolean?) = Unit

            override suspend fun rememberTitle(details: TitleDetailsView) = Unit
        }
    }
}

/** What signing out and in again does to the downloads kept for an account. */
public interface StoredDownloads {
    /** Whose the kept downloads are, or null when there are none. */
    public suspend fun owner(): Owner?

    /** Stops any download and deletes every file and row. */
    public suspend fun removeAll(): Outcome<Unit>

    /** The server signed this phone out: every download stops and waits, kept, for the same account. */
    public suspend fun lock()

    /** [owner] signed in again: what was kept plays, and what was on its way goes on once the server is back. */
    public suspend fun unlock(owner: Owner)
}
