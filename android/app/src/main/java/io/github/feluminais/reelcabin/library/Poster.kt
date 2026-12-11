package io.github.feluminais.reelcabin.library

import android.content.Context
import coil3.ImageLoader
import coil3.decode.DataSource
import coil3.decode.ImageSource
import coil3.disk.DiskCache
import coil3.fetch.FetchResult
import coil3.fetch.Fetcher
import coil3.fetch.SourceFetchResult
import coil3.key.Keyer
import coil3.request.Options
import io.github.feluminais.reelcabin.net.Api
import okio.Buffer
import okio.FileSystem
import okio.Path.Companion.toOkioPath
import java.io.IOException

/**
 * A TMDB poster the server keeps, at one of the widths it serves. [name] is a plain file name, so it can go into a
 * route and a cache key as it is.
 */
@ConsistentCopyVisibility
public data class Poster internal constructor(val name: String, val width: Int) {
    /** Under the API root. It carries no token, which goes only in the Authorization header. */
    val route: String
        get() = "images/$width/$name"

    internal val key: String
        get() = "w$width/$name"

    public companion object {
        /** The width a card shows. The server keeps 300 (stills), 342 and 780; 342 fills a phone's card. */
        public const val CARD_WIDTH: Int = 342

        /** The width the server keeps people's photos at. */
        public const val PERSON_WIDTH: Int = 185

        /**
         * The poster at [path], such as "/abc123.jpg", or null when there is none or the path is anything but "/" and one
         * plain file name.
         *
         * Keep in step with TmdbImageName.cs: the server answers any other name with 404.
         */
        public fun of(path: String?, width: Int = CARD_WIDTH): Poster? {
            val name = path?.removePrefix("/")?.takeIf { path.startsWith("/") && NAME.matches(it) } ?: return null
            return Poster(name, width)
        }

        private val NAME = Regex("""[A-Za-z0-9]{1,120}\.(?:jpg|png)""")
    }
}

/** The poster's bytes, through [Api]: the pinned client, the token in the header, and the server's other addresses. */
internal suspend fun Api.posterBytes(poster: Poster): ByteArray = openStream(poster.route, null, null).use { response ->
    val source = checkNotNull(response.body).source()
    // One more than the limit tells a file that is too large from one that is exactly as large.
    source.request(MAX_BYTES + 1)
    if (source.buffer.size > MAX_BYTES) throw IOException("The poster is larger than $MAX_BYTES bytes.")
    source.buffer.readByteArray()
}

/**
 * A loader for one session's posters. It has no network fetcher of its own, so nothing reaches the network but
 * through [api]. [disk] is shared by every session's loader, in app-private storage.
 */
public fun posterLoader(context: Context, api: Api, disk: DiskCache): ImageLoader =
    ImageLoader.Builder(context)
        .diskCache(disk)
        .components {
            add(PosterKeyer())
            add(PosterFetcher.Factory(api))
        }
        .build()

/** The disk cache for posters, under [Context.getCacheDir], which Android may clear when space runs short. */
public fun posterDiskCache(context: Context): DiskCache =
    DiskCache.Builder().directory(context.cacheDir.resolve(POSTER_FOLDER).toOkioPath()).maxSizeBytes(MAX_DISK_BYTES).build()

private class PosterKeyer : Keyer<Poster> {
    override fun key(data: Poster, options: Options): String = data.key
}

private class PosterFetcher(
    private val poster: Poster,
    private val options: Options,
    private val api: Api,
    private val disk: DiskCache?,
) : Fetcher {
    override suspend fun fetch(): FetchResult {
        val fileSystem = options.fileSystem
        if (options.diskCachePolicy.readEnabled) {
            disk?.openSnapshot(poster.key)?.let { return fromDisk(it, fileSystem) }
        }

        val bytes = api.posterBytes(poster)
        if (options.diskCachePolicy.writeEnabled) {
            disk?.openEditor(poster.key)?.let { editor ->
                try {
                    fileSystem.write(editor.data) { write(bytes) }
                    editor.commitAndOpenSnapshot()?.let { return fromDisk(it, fileSystem) }
                } catch (e: IOException) {
                    editor.abort()
                    throw e
                }
            }
        }
        return SourceFetchResult(ImageSource(Buffer().write(bytes), fileSystem), null, DataSource.NETWORK)
    }

    private fun fromDisk(snapshot: DiskCache.Snapshot, fileSystem: FileSystem): FetchResult =
        SourceFetchResult(ImageSource(snapshot.data, fileSystem, poster.key, snapshot), null, DataSource.DISK)

    class Factory(private val api: Api) : Fetcher.Factory<Poster> {
        override fun create(data: Poster, options: Options, imageLoader: ImageLoader): Fetcher =
            PosterFetcher(data, options, api, imageLoader.diskCache)
    }
}

// Keep in step with MaxBytes in RemoteImages.cs: the largest poster a viewer takes from a server.
private const val MAX_BYTES = 10L * 1024 * 1024

// A few thousand posters at 342: a large library seen whole, a small share of a phone's storage.
private const val MAX_DISK_BYTES = 256L * 1024 * 1024
private const val POSTER_FOLDER = "posters"
