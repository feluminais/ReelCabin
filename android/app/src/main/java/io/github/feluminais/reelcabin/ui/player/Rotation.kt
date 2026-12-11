package io.github.feluminais.reelcabin.ui.player

import android.app.Activity
import android.content.pm.ActivityInfo
import android.content.res.Configuration
import android.provider.Settings
import android.view.OrientationEventListener
import androidx.activity.compose.LocalActivity
import androidx.compose.runtime.Composable
import androidx.compose.runtime.DisposableEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.platform.LocalConfiguration

/**
 * Opens the player in landscape, whichever way the phone is held, and leaves the phone's own rotation setting as it is.
 * Returns what the Rotate button does: turn between portrait and landscape. Landscape stays until Rotate is pressed or
 * the player closes. So does portrait with auto-rotate off. With auto-rotate on, portrait holds until the phone is held
 * upright, and from then on the phone's turns lead.
 */
@Composable
internal fun rememberRotate(): () -> Unit {
    val activity = LocalActivity.current ?: return {}
    val landscape = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE
    var forced by rememberSaveable { mutableStateOf<Turn?>(Turn.Landscape) }

    DisposableEffect(activity, forced) {
        val turn = forced
        activity.requestedOrientation = turn?.orientation ?: ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        val listener = if (turn == Turn.Portrait && autoRotates(activity)) HeldUpright(activity) { forced = null } else null
        listener?.takeIf { it.canDetectOrientation() }?.enable()
        onDispose { listener?.disable() }
    }
    DisposableEffect(activity) {
        val me = Any()
        turning = me
        // Closing the player gives the phone its say back, unless the next episode's player is already open.
        onDispose {
            if (turning === me && !activity.isChangingConfigurations) {
                activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
            }
        }
    }
    return { forced = if (landscape) Turn.Portrait else Turn.Landscape }
}

/** The player that opened last. Two are open while one episode's page gives way to the next one's. */
private var turning: Any? = null

internal enum class Turn(val orientation: Int) {
    Portrait(ActivityInfo.SCREEN_ORIENTATION_PORTRAIT),
    Landscape(ActivityInfo.SCREEN_ORIENTATION_USER_LANDSCAPE),
}

/** Whether the phone's auto-rotate is on. */
private fun autoRotates(activity: Activity): Boolean =
    Settings.System.getInt(activity.contentResolver, Settings.System.ACCELEROMETER_ROTATION, 0) == 1

/** Calls [onHeld] once the phone is held upright, either way up. */
private class HeldUpright(activity: Activity, private val onHeld: () -> Unit) : OrientationEventListener(activity) {
    override fun onOrientationChanged(degrees: Int) {
        if (degrees == ORIENTATION_UNKNOWN || !isUpright(degrees)) return
        disable()
        onHeld()
    }
}

/** Whether a phone turned [degrees] from upright is held upright, either way up. Half turned it is not. */
internal fun isUpright(degrees: Int): Boolean {
    val off = degrees % HALF_TURN
    return off <= TILT || off >= HALF_TURN - TILT
}

private const val TILT = 30
private const val HALF_TURN = 180
