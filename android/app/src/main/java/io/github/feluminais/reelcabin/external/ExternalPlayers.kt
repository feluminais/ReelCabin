package io.github.feluminais.reelcabin.external

import android.content.ClipData
import android.content.Context
import android.content.Intent
import android.content.pm.PackageManager
import android.content.pm.ResolveInfo
import android.os.Build
import androidx.core.net.toUri
import kotlin.math.roundToLong

/** A video app on this phone, by its package and the name it shows. */
public data class ExternalPlayer(val packageName: String, val label: String)

/** The video apps on this phone that can play what the app hands out. */
public fun interface InstalledPlayers {
    public fun installed(): List<ExternalPlayer>
}

/**
 * Starts other video apps on a file: the proxy's loopback URL, or a `content://` URI for a downloaded file. The app
 * picks the player itself, so it always knows whose answer comes back. An intent here never carries
 * FLAG_ACTIVITY_NEW_TASK: started that way, Android cancels the result at once.
 */
public class ExternalPlayers(context: Context) : InstalledPlayers {
    private val app = context.applicationContext

    /** Apps that view video over HTTP, by name. This app left out. Asks the package manager, so not on the main thread. */
    override fun installed(): List<ExternalPlayer> {
        val manager = app.packageManager
        val probe = Intent(Intent.ACTION_VIEW).setDataAndType(PROBE_URL.toUri(), VIDEO_TYPE)
        return query(manager, probe)
            .map { it.activityInfo.applicationInfo }
            .distinctBy { it.packageName }
            .filter { it.packageName != app.packageName }
            .map { ExternalPlayer(it.packageName, it.loadLabel(manager).toString()) }
            .sortedBy { it.label.lowercase() }
    }

    /** [url] is the video. [subtitleUrls] go only to the players known to take them. */
    public fun intentFor(player: ExternalPlayer, url: String, title: String, startS: Double, subtitleUrls: List<String>): Intent {
        val launch = externalLaunch(player, url, title, startS, subtitleUrls)
        val intent = Intent(Intent.ACTION_VIEW)
            .setPackage(launch.packageName)
            .setDataAndType(launch.uri.toUri(), launch.type)
        launch.extras.forEach { (name, value) ->
            when (value) {
                is String -> intent.putExtra(name, value)
                is Int -> intent.putExtra(name, value)
                is Long -> intent.putExtra(name, value)
                is Boolean -> intent.putExtra(name, value)
                is List<*> -> intent.putExtra(name, value.map { it.toString().toUri() }.toTypedArray())
            }
        }
        if (launch.grantsRead) {
            // Read access for this one intent, to the video and every subtitle the player is told of.
            val uris = (listOf(launch.uri) + subtitleUrls).map(String::toUri)
            intent.clipData = ClipData.newRawUri(null, uris.first()).apply { uris.drop(1).forEach { addItem(ClipData.Item(it)) } }
            intent.addFlags(Intent.FLAG_GRANT_READ_URI_PERMISSION)
        }
        return intent
    }

    private fun query(manager: PackageManager, probe: Intent): List<ResolveInfo> =
        if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.TIRAMISU) {
            manager.queryIntentActivities(probe, PackageManager.ResolveInfoFlags.of(PackageManager.MATCH_DEFAULT_ONLY.toLong()))
        } else {
            @Suppress("DEPRECATION") // The flags overload above is API 33+.
            manager.queryIntentActivities(probe, PackageManager.MATCH_DEFAULT_ONLY)
        }

    private companion object {
        // What every handed-out URL looks like to a player's intent filter.
        const val PROBE_URL = "http://127.0.0.1/video.mkv"
    }
}

/** What a player is started with, as plain values: [ExternalPlayers.intentFor] builds the intent from it. */
internal data class ExternalLaunch(val packageName: String, val uri: String, val extras: Map<String, Any>, val grantsRead: Boolean) {
    // Any video: each player works the format out, and VLC passes on only a video type to its player.
    val type: String get() = VIDEO_TYPE
}

/**
 * The extras each player is documented to read: VLC its position in ms as a long (or from_start, since without one it
 * opens where its own history says) and one subtitle location; mpv-android its position in ms and a list of subtitle
 * URIs. MX Player, and Just Player and Next Player which copy its API, the same plus return_result. Any other player
 * gets the URL alone. A list value is an array of URIs.
 */
internal fun externalLaunch(
    player: ExternalPlayer,
    url: String,
    title: String,
    startS: Double,
    subtitleUrls: List<String>,
): ExternalLaunch {
    val ms = (startS.coerceAtLeast(0.0) * MS_PER_SECOND).roundToLong()
    val extras: Map<String, Any> = when (kindOf(player.packageName)) {
        PlayerKind.Vlc -> buildMap {
            put("title", title)
            if (ms > 0) put("position", ms) else put("from_start", true)
            subtitleUrls.firstOrNull()?.let { put("subtitles_location", it) }
        }
        PlayerKind.Mpv -> buildMap {
            put("title", title)
            put("position", ms.coerceAtMost(Int.MAX_VALUE.toLong()).toInt())
            if (subtitleUrls.isNotEmpty()) put("subs", subtitleUrls)
        }
        PlayerKind.MxFamily -> buildMap {
            put("title", title)
            put("position", ms.coerceAtMost(Int.MAX_VALUE.toLong()).toInt())
            if (subtitleUrls.isNotEmpty()) put("subs", subtitleUrls)
            put("return_result", true)
        }
        PlayerKind.Other -> emptyMap()
    }
    return ExternalLaunch(player.packageName, url, extras, grantsRead = url.startsWith(CONTENT_SCHEME))
}

/** The players whose intent extras and results are known. */
internal enum class PlayerKind { Vlc, Mpv, MxFamily, Other }

internal fun kindOf(packageName: String): PlayerKind = when (packageName) {
    "org.videolan.vlc" -> PlayerKind.Vlc
    "is.xyz.mpv" -> PlayerKind.Mpv
    "com.mxtech.videoplayer.ad", "com.mxtech.videoplayer.pro", "com.brouken.player", "dev.anilbeesetti.nextplayer" -> PlayerKind.MxFamily
    else -> PlayerKind.Other
}

private const val VIDEO_TYPE = "video/*"
private const val CONTENT_SCHEME = "content://"
private const val MS_PER_SECOND = 1000.0
