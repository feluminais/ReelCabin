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
 * The player's Rotate button: turns the app between portrait and landscape and leaves the phone's own rotation setting
 * as it is. With auto-rotate off, the app stays turned until Rotate is pressed again or the player closes. With
 * auto-rotate on, the turn holds until the phone is held the same way. From then on the phone's turns lead again, so
 * turning it back undoes the turn. Returns what the button does.
 */
@Composable
internal fun rememberRotate(): () -> Unit {
    val activity = LocalActivity.current ?: return {}
    val landscape = LocalConfiguration.current.orientation == Configuration.ORIENTATION_LANDSCAPE
    var forced by rememberSaveable { mutableStateOf<Turn?>(null) }

    DisposableEffect(activity, forced) {
        val turn = forced
        activity.requestedOrientation = turn?.orientation ?: ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED
        val listener = if (turn != null && autoRotates(activity)) HeldWay(activity, turn) { forced = null } else null
        listener?.takeIf { it.canDetectOrientation() }?.enable()
        onDispose { listener?.disable() }
    }
    DisposableEffect(activity) {
        // Closing the player gives the phone its say back.
        onDispose { if (!activity.isChangingConfigurations) activity.requestedOrientation = ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED }
    }
    return { forced = if (landscape) Turn.Portrait else Turn.Landscape }
}

internal enum class Turn(val orientation: Int) {
    Portrait(ActivityInfo.SCREEN_ORIENTATION_PORTRAIT),
    Landscape(ActivityInfo.SCREEN_ORIENTATION_USER_LANDSCAPE),
}

/** Whether the phone's auto-rotate is on. */
private fun autoRotates(activity: Activity): Boolean =
    Settings.System.getInt(activity.contentResolver, Settings.System.ACCELEROMETER_ROTATION, 0) == 1

/** Calls [onHeld] once the phone is held the way of [turn]. */
private class HeldWay(activity: Activity, private val turn: Turn, private val onHeld: () -> Unit) : OrientationEventListener(activity) {
    override fun onOrientationChanged(degrees: Int) {
        if (degrees == ORIENTATION_UNKNOWN || heldAs(degrees) != turn) return
        disable()
        onHeld()
    }
}

/**
 * The way a phone turned [degrees] from upright is held, or null while it is between the two, so a phone half turned
 * neither holds nor releases a turn.
 */
internal fun heldAs(degrees: Int): Turn? = when (degrees % FULL_TURN) {
    in 0..TILT, in (FULL_TURN - TILT) until FULL_TURN, in (HALF_TURN - TILT)..(HALF_TURN + TILT) -> Turn.Portrait
    in (QUARTER_TURN - TILT)..(QUARTER_TURN + TILT), in (THREE_QUARTERS - TILT)..(THREE_QUARTERS + TILT) -> Turn.Landscape
    else -> null
}

private const val TILT = 30
private const val QUARTER_TURN = 90
private const val HALF_TURN = 180
private const val THREE_QUARTERS = 270
private const val FULL_TURN = 360
