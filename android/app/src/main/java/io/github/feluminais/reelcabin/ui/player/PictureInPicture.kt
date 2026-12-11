package io.github.feluminais.reelcabin.ui.player

import android.app.PendingIntent
import android.app.PictureInPictureParams
import android.app.RemoteAction
import android.content.BroadcastReceiver
import android.content.Context
import android.content.Intent
import android.content.IntentFilter
import android.content.pm.PackageManager
import android.graphics.drawable.Icon
import android.os.Build
import android.util.Rational
import androidx.activity.ComponentActivity
import androidx.activity.compose.LocalActivity
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.res.stringResource
import androidx.core.app.PictureInPictureModeChangedInfo
import androidx.core.content.ContextCompat
import androidx.core.util.Consumer
import io.github.feluminais.reelcabin.R
import kotlin.math.roundToInt

/**
 * Picture-in-picture for the player. [small] is whether the player shows in the small window now, and [enter], where
 * the phone has the feature, puts it there. The small window has play or pause. [onBounds] takes where the picture is on screen, for the window to grow from.
 */
internal class PictureInPicture(val small: Boolean, val enter: (() -> Unit)?, val onBounds: (Rect) -> Unit = {})

/** With [floatOnHome], going home while it plays puts the player in the small window, where [canFloatOnHome]. */
@Composable
internal fun rememberPictureInPicture(playing: Boolean, floatOnHome: Boolean, onPlayPause: () -> Unit): PictureInPicture {
    val activity = LocalActivity.current as? ComponentActivity
    if (activity == null || !hasPictureInPicture(activity)) {
        return PictureInPicture(small = false, enter = null)
    }
    var small by remember { mutableStateOf(activity.isInPictureInPictureMode) }
    var hint by remember { mutableStateOf<android.graphics.Rect?>(null) }
    val playPause by rememberUpdatedState(onPlayPause)
    val play = stringResource(R.string.player_play)
    val pause = stringResource(R.string.player_pause)

    DisposableEffect(activity) {
        val modes = Consumer<PictureInPictureModeChangedInfo> { small = it.isInPictureInPictureMode }
        val taps = object : BroadcastReceiver() {
            override fun onReceive(context: Context, intent: Intent) = playPause()
        }
        activity.addOnPictureInPictureModeChangedListener(modes)
        ContextCompat.registerReceiver(activity, taps, IntentFilter(PLAY_PAUSE), ContextCompat.RECEIVER_NOT_EXPORTED)
        onDispose {
            activity.removeOnPictureInPictureModeChangedListener(modes)
            activity.unregisterReceiver(taps)
            // Off the player, going home leaves the app as it is.
            activity.setPictureInPictureParams(params(activity, Shown(playing = false, play, hint = null), autoEnter = false))
        }
    }
    val shown = Shown(playing, if (playing) pause else play, hint)
    val autoEnter = playing && floatOnHome
    DisposableEffect(activity, shown, autoEnter) {
        activity.setPictureInPictureParams(params(activity, shown, autoEnter))
        onDispose { }
    }
    return PictureInPicture(
        small,
        enter = { activity.enterPictureInPictureMode(params(activity, shown, autoEnter)) },
        onBounds = { if (!small) hint = fitted(it) },
    )
}

private fun hasPictureInPicture(context: Context): Boolean =
    context.packageManager.hasSystemFeature(PackageManager.FEATURE_PICTURE_IN_PICTURE)

/** Whether this phone can put the player in the small window when the viewer goes home (Android 12 and later). */
internal fun canFloatOnHome(context: Context): Boolean =
    Build.VERSION.SDK_INT >= Build.VERSION_CODES.S && hasPictureInPicture(context)

/** What the small window offers: play or pause, named [label], and the picture's place on screen. */
private data class Shown(val playing: Boolean, val label: String, val hint: android.graphics.Rect?)

/** A 16:9 picture centred in [bounds], as the player letterboxes it. */
private fun fitted(bounds: Rect): android.graphics.Rect {
    val width = minOf(bounds.width, bounds.height * WIDE / TALL)
    val height = width * TALL / WIDE
    val left = bounds.center.x - width / 2
    val top = bounds.center.y - height / 2
    return android.graphics.Rect(left.roundToInt(), top.roundToInt(), (left + width).roundToInt(), (top + height).roundToInt())
}

private fun params(context: Context, shown: Shown, autoEnter: Boolean): PictureInPictureParams {
    val playing = shown.playing
    val label = shown.label
    val tap = PendingIntent.getBroadcast(
        context,
        0,
        Intent(PLAY_PAUSE).setPackage(context.packageName),
        PendingIntent.FLAG_IMMUTABLE or PendingIntent.FLAG_UPDATE_CURRENT,
    )
    val icon = Icon.createWithResource(context, if (playing) android.R.drawable.ic_media_pause else android.R.drawable.ic_media_play)
    return PictureInPictureParams.Builder()
        .setAspectRatio(Rational(WIDE, TALL))
        .setActions(listOf(RemoteAction(icon, label, label, tap)))
        .setSourceRectHint(shown.hint)
        .apply { if (Build.VERSION.SDK_INT >= Build.VERSION_CODES.S) setAutoEnterEnabled(autoEnter) }
        .build()
}

private const val PLAY_PAUSE = "io.github.feluminais.reelcabin.PLAY_PAUSE"
private const val WIDE = 16
private const val TALL = 9
