package io.github.feluminais.reelcabin.ui.player

import androidx.activity.compose.BackHandler
import androidx.compose.foundation.layout.BoxScope
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.layout.safeDrawingPadding
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.saveable.Saver
import androidx.compose.runtime.saveable.rememberSaveable
import androidx.compose.runtime.setValue
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.unit.dp
import kotlinx.coroutines.delay
import kotlin.time.Duration.Companion.seconds

/**
 * The player's Lock: while [locked], the controls stay away and a touch only brings the slider that unlocks, for a few
 * seconds. Back brings it too.
 */
@Stable
internal class PlayerLock(locked: Boolean = false) {
    var locked: Boolean by mutableStateOf(locked)
        private set

    var sliderShown: Boolean by mutableStateOf(false)
        private set

    fun lock() {
        locked = true
        sliderShown = true
    }

    fun unlock() {
        locked = false
        sliderShown = false
    }

    fun onTap() {
        sliderShown = !sliderShown
    }

    fun showSlider() {
        sliderShown = true
    }

    fun hideSlider() {
        sliderShown = false
    }

    companion object {
        val Saver: Saver<PlayerLock, Boolean> = Saver(save = { it.locked }, restore = { PlayerLock(it) })
    }
}

/** A lock kept across a turn of the screen. The film ending unlocks it. */
@Composable
internal fun rememberPlayerLock(ended: Boolean): PlayerLock {
    val lock = rememberSaveable(saver = PlayerLock.Saver) { PlayerLock() }
    LaunchedEffect(ended) { if (ended) lock.unlock() }
    return lock
}

/** The slider that unlocks, at the bottom while [lock] shows it. [onUnlock] runs after an unlock. */
@Composable
internal fun BoxScope.UnlockLayer(lock: PlayerLock, onUnlock: () -> Unit) {
    BackHandler(enabled = lock.locked) { lock.showSlider() }
    LaunchedEffect(lock.sliderShown) {
        if (lock.sliderShown) {
            delay(SLIDER_SHOWN_FOR)
            lock.hideSlider()
        }
    }
    if (lock.locked && lock.sliderShown) {
        UnlockSlider(
            onUnlock = {
                lock.unlock()
                onUnlock()
            },
            modifier = Modifier
                .align(Alignment.BottomCenter)
                .safeDrawingPadding()
                .padding(bottom = 32.dp),
        )
    }
}

private val SLIDER_SHOWN_FOR = 3.seconds
