package io.github.feluminais.reelcabin.ui.player

import android.text.format.DateFormat
import androidx.compose.foundation.clickable
import androidx.compose.foundation.layout.Box
import androidx.compose.foundation.layout.heightIn
import androidx.compose.foundation.layout.padding
import androidx.compose.foundation.shape.RoundedCornerShape
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.ProvidableCompositionLocal
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableIntStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.setValue
import androidx.compose.runtime.staticCompositionLocalOf
import androidx.compose.ui.Alignment
import androidx.compose.ui.Modifier
import androidx.compose.ui.draw.clip
import androidx.compose.ui.platform.LocalConfiguration
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.unit.dp
import io.github.feluminais.reelcabin.R
import io.github.feluminais.reelcabin.player.PlayerState
import kotlinx.coroutines.delay
import java.util.Date
import kotlin.math.abs
import kotlin.time.Duration.Companion.milliseconds

/** The time of day in milliseconds since 1970. Previews and tests stop it. */
@Suppress("CompositionLocalAllowlist") // As a parameter it would pass through the whole player for them.
internal val LocalNow: ProvidableCompositionLocal<() -> Long> = staticCompositionLocalOf { System::currentTimeMillis }

/** How long the film still takes, in seconds: [chosen] is the one that shows, [other] the one a tap shows instead, if any. */
internal data class TimeToEnd(val chosen: Double, val other: Double?)

/**
 * The credits count only until they run, and [skipCredits] leaves them out. Null while the length isn't known. At another
 * [speed] the rest takes longer or shorter.
 */
internal fun timeToEnd(positionS: Double, durationS: Double, speed: Double, creditsStartS: Double?, skipCredits: Boolean): TimeToEnd? {
    if (durationS <= 0.0 || speed <= 0.0) return null
    val toEnd = (durationS - positionS).coerceAtLeast(0.0) / speed
    if (creditsStartS == null || creditsStartS <= positionS || creditsStartS >= durationS) return TimeToEnd(toEnd, null)
    val toCredits = (creditsStartS - positionS) / speed
    return if (skipCredits) TimeToEnd(toCredits, toEnd) else TimeToEnd(toEnd, toCredits)
}

/**
 * Keeps the end where it was while the film plays: the place comes in steps, which would have the time go back and forth
 * between two minutes. A seek, another speed or a wait for data moves it.
 */
internal class SteadyEnd {
    private var at = 0L

    fun of(fresh: Long, playing: Boolean): Long {
        if (!playing || abs(fresh - at) > SLACK_MS) at = fresh
        return at
    }

    private companion object {
        const val SLACK_MS = 3_000
    }
}

/**
 * "Ends at 02:03", in the phone's 12 or 24 hour format. A tap switches between the end with the closing credits and
 * without them, where the film's credits are known and still to come. While paused the time moves on.
 */
@Composable
internal fun EndsAt(
    playback: PlayerState,
    speed: Double,
    creditsStartS: Double?,
    skipCredits: Boolean,
    onSkipCreditsChange: (Boolean) -> Unit,
    modifier: Modifier = Modifier,
) {
    val left = timeToEnd(playback.positionS, playback.durationS, speed, creditsStartS, skipCredits) ?: return
    val now = LocalNow.current
    var minutes by remember { mutableIntStateOf(0) }
    val steady = remember(skipCredits, minutes) { SteadyEnd() }
    val end = steady.of(now() + millis(left.chosen), playback.playing)
    if (!playback.playing) {
        LaunchedEffect(minutes, end) {
            delay((MINUTE_MS - end % MINUTE_MS).milliseconds)
            minutes++
        }
    }
    val context = LocalContext.current
    val format = remember(context, LocalConfiguration.current) { DateFormat.getTimeFormat(context) }
    val other = left.other?.let { seconds ->
        val time = format.format(Date(end + millis(seconds) - millis(left.chosen)))
        stringResource(if (skipCredits) R.string.player_end_with_credits else R.string.player_end_without_credits, time)
    }
    Box(
        modifier
            .heightIn(min = 40.dp)
            .clip(RoundedCornerShape(8.dp))
            .then(if (other == null) Modifier else Modifier.clickable(onClickLabel = other) { onSkipCreditsChange(!skipCredits) })
            .padding(horizontal = 4.dp),
        contentAlignment = Alignment.Center,
    ) {
        Text(
            stringResource(R.string.player_ends_at, format.format(Date(end))),
            style = MaterialTheme.typography.labelMedium.copy(fontFeatureSettings = "tnum"),
        )
    }
}

private fun millis(seconds: Double): Long = (seconds * MILLIS_PER_SECOND).toLong()

private const val MILLIS_PER_SECOND = 1_000
private const val MINUTE_MS = 60_000L
