package io.github.feluminais.reelcabin.ui.player

import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.lifecycle.Lifecycle
import androidx.lifecycle.compose.LocalLifecycleOwner
import androidx.lifecycle.compose.currentStateAsState
import io.github.feluminais.reelcabin.player.ConnectionReader
import io.github.feluminais.reelcabin.player.ConnectionStats
import kotlinx.coroutines.delay
import kotlin.time.Duration.Companion.seconds

/** How the film is arriving, read once a second for as long as this is on screen. Nothing reads it before or after. */
@Composable
internal fun rememberConnectionStats(connection: ConnectionReader): ConnectionStats? {
    var stats by remember { mutableStateOf<ConnectionStats?>(null) }
    val reader by rememberUpdatedState(connection)
    val state by LocalLifecycleOwner.current.lifecycle.currentStateAsState()
    val shown = state.isAtLeast(Lifecycle.State.STARTED)
    LaunchedEffect(shown) {
        while (shown) {
            stats = reader.readConnectionStats()
            delay(READ_EVERY)
        }
    }
    return stats
}

private val READ_EVERY = 1.seconds
