package io.github.feluminais.reelcabin.ui.player

import io.github.feluminais.reelcabin.player.Chapter
import kotlin.math.abs
import kotlin.math.pow

/**
 * Computes the incremental seek delta (in seconds) for a horizontal drag step.
 *
 * Slow drags move at a fixed [BASE_SEC_PER_DP] rate independent of video length, so short clips don't need a full-screen
 * swipe and long movies don't jump minutes on a small nudge. Faster drags accelerate smoothly with finger speed, and
 * sustained drags on longer videos add a gentle distance assist.
 */
internal fun smartSeekStepS(
    dxDp: Float,
    dtSeconds: Float,
    totalDraggedDp: Float,
    durationS: Double,
): Double {
    if (dxDp == 0f || durationS <= 0.0) return 0.0
    val dt = dtSeconds.coerceIn(MIN_DT_S, MAX_DT_S)
    val speed = abs(dxDp) / dt
    val maxVelMult = if (durationS <= SHORT_VIDEO_S) SHORT_MAX_VEL_MULT else LONG_MAX_VEL_MULT
    val velMult = if (speed <= SLOW_SPEED_DP_S) {
        1.0
    } else {
        (1.0 + ((speed - SLOW_SPEED_DP_S) / SPEED_SCALE_DP_S).toDouble().pow(VEL_EXPONENT)).coerceAtMost(maxVelMult)
    }
    val distMult = if (durationS > LONG_ASSIST_MIN_S && abs(totalDraggedDp) > DIST_THRESHOLD_DP) {
        1.0 + ((abs(totalDraggedDp) - DIST_THRESHOLD_DP) / DIST_SCALE_DP).toDouble().coerceAtMost(MAX_DIST_BONUS)
    } else {
        1.0
    }
    return dxDp * BASE_SEC_PER_DP * velMult * distMult
}

/** Returns the active chapter at [positionS], or null when [chapters] is empty or before the first chapter. */
internal fun chapterAt(chapters: List<Chapter>, positionS: Double): Chapter? {
    if (chapters.isEmpty()) return null
    return chapters.lastOrNull { it.timeS <= positionS + CHAPTER_EPSILON_S }
}

/** Index of the active chapter at [positionS], or -1 when none matches. */
internal fun chapterIndexAt(chapters: List<Chapter>, positionS: Double): Int {
    if (chapters.isEmpty()) return -1
    return chapters.indexOfLast { it.timeS <= positionS + CHAPTER_EPSILON_S }
}

/** Target time in seconds when jumping to the previous chapter, or null when already at the first chapter start. */
internal fun previousChapterTimeS(chapters: List<Chapter>, positionS: Double): Double? {
    val index = chapterIndexAt(chapters, positionS)
    if (index < 0) return null
    val current = chapters[index]
    // If more than 3 seconds into the current chapter, jump to its start. Otherwise go to the previous chapter.
    return when {
        positionS - current.timeS > RESTART_CHAPTER_THRESHOLD_S -> current.timeS
        index > 0 -> chapters[index - 1].timeS
        else -> current.timeS
    }
}

/** Target time in seconds when jumping to the next chapter, or null when on the last chapter. */
internal fun nextChapterTimeS(chapters: List<Chapter>, positionS: Double): Double? {
    val index = chapterIndexAt(chapters, positionS)
    val next = index + 1
    return chapters.getOrNull(next)?.timeS
}

private const val BASE_SEC_PER_DP = 0.12
private const val SLOW_SPEED_DP_S = 140f
private const val SPEED_SCALE_DP_S = 180f
private const val VEL_EXPONENT = 1.35
private const val SHORT_VIDEO_S = 60.0
private const val SHORT_MAX_VEL_MULT = 2.0
private const val LONG_MAX_VEL_MULT = 12.0
private const val LONG_ASSIST_MIN_S = 120.0
private const val DIST_THRESHOLD_DP = 160f
private const val DIST_SCALE_DP = 240f
private const val MAX_DIST_BONUS = 2.5
private const val MIN_DT_S = 0.008f
private const val MAX_DT_S = 0.25f
private const val CHAPTER_EPSILON_S = 0.25
private const val RESTART_CHAPTER_THRESHOLD_S = 3.0
