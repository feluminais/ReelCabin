package io.github.feluminais.reelcabin.ui.player

import android.app.Activity
import android.content.pm.ActivityInfo
import androidx.activity.compose.LocalActivity
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.setValue
import androidx.compose.ui.test.junit4.v2.createComposeRule
import org.junit.Rule
import org.junit.Test
import org.junit.runner.RunWith
import org.robolectric.RobolectricTestRunner
import org.robolectric.annotation.Config
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

@RunWith(RobolectricTestRunner::class)
class RotationTest {
    @get:Rule
    val compose = createComposeRule()

    private var first by mutableStateOf(true)
    private var second by mutableStateOf(false)
    private lateinit var activity: Activity
    private lateinit var rotate: () -> Unit

    @Test
    fun IsUpright_UprightOrUpsideDown_ButNotHalfwayOrOnItsSide() {
        listOf(0, 20, 350, 180, 160).forEach { assertTrue(isUpright(it), "$it°") }
        listOf(45, 70, 90, 110, 135, 225, 270, 315).forEach { assertFalse(isUpright(it), "$it°") }
    }

    @Test
    fun ThePlayer_OpensInLandscape_AndGivesThePhoneItsSayBack() {
        show()
        assertEquals(LANDSCAPE, turnedTo())

        first = false

        assertEquals(ActivityInfo.SCREEN_ORIENTATION_UNSPECIFIED, turnedTo())
    }

    @Test
    @Config(qualifiers = "land")
    fun Rotate_TurnsALandscapePlayerToPortrait() {
        show()

        compose.runOnIdle { rotate() }

        assertEquals(ActivityInfo.SCREEN_ORIENTATION_PORTRAIT, turnedTo())
    }

    @Test
    fun TheNextEpisode_StaysInLandscape_WhenTheLastPlayerClosesAfterItOpened() {
        show()
        second = true
        compose.waitForIdle()

        first = false

        assertEquals(LANDSCAPE, turnedTo())
    }

    private fun show() = compose.setContent {
        activity = checkNotNull(LocalActivity.current)
        if (first) rotate = rememberRotate()
        if (second) rememberRotate()
    }

    private fun turnedTo(): Int = compose.runOnIdle { activity.requestedOrientation }

    private companion object {
        const val LANDSCAPE = ActivityInfo.SCREEN_ORIENTATION_USER_LANDSCAPE
    }
}
