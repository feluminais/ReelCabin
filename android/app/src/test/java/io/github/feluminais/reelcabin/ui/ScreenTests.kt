package io.github.feluminais.reelcabin.ui

import androidx.annotation.PluralsRes
import androidx.annotation.StringRes
import androidx.compose.runtime.Composable
import androidx.compose.runtime.remember
import androidx.compose.ui.platform.LocalContext
import androidx.compose.ui.semantics.ProgressBarRangeInfo
import androidx.compose.ui.test.ExperimentalTestApi
import androidx.compose.ui.test.SemanticsMatcher
import androidx.compose.ui.test.hasProgressBarRangeInfo
import androidx.compose.ui.test.hasText
import androidx.compose.ui.test.junit4.ComposeContentTestRule
import androidx.lifecycle.ViewModel
import androidx.lifecycle.ViewModelProvider
import androidx.lifecycle.ViewModelStore
import androidx.lifecycle.viewmodel.initializer
import androidx.lifecycle.viewmodel.viewModelFactory
import coil3.ImageLoader
import io.github.feluminais.reelcabin.net.fixture
import org.robolectric.RuntimeEnvironment

/**
 * Makes a view model in [this] store, as the app's session store does. The test ends it with [ViewModelStore.clear],
 * which cancels its work without waiting on the main looper the test itself runs on.
 */
internal inline fun <reified T : ViewModel> ViewModelStore.make(noinline create: () -> T): T =
    ViewModelProvider.create(this, viewModelFactory { initializer { create() } })[T::class]

/** The app's own string, so a test reads what a viewer reads. */
internal fun text(@StringRes id: Int, vararg args: Any): String =
    RuntimeEnvironment.getApplication().getString(id, *args)

internal fun plural(@PluralsRes id: Int, count: Int): String =
    RuntimeEnvironment.getApplication().resources.getQuantityString(id, count, count)

/** A loader without the app's poster fetcher: every poster stays the plain tile, and nothing is read from disk. */
@Composable
internal fun noPosters(): ImageLoader {
    val context = LocalContext.current
    return remember(context) { ImageLoader(context) }
}

/** The spinner a page shows while it has nothing yet. */
internal val spinner: SemanticsMatcher = hasProgressBarRangeInfo(ProgressBarRangeInfo.Indeterminate)

// The answers come from a MockWebServer on other threads, in real time.
private const val WAIT_MS = 5_000L

@OptIn(ExperimentalTestApi::class)
internal fun ComposeContentTestRule.waitFor(matcher: SemanticsMatcher) {
    waitUntilAtLeastOneExists(matcher, WAIT_MS)
}

internal fun ComposeContentTestRule.waitForText(text: String) {
    waitFor(hasText(text))
}

/**
 * For what the server sees, which the screen doesn't show. Each check first runs the main looper, where the view model
 * starts its calls: waitUntil alone only checks.
 */
internal fun ComposeContentTestRule.waitFor(condition: () -> Boolean) {
    waitUntil(WAIT_MS) { runOnIdle(condition) }
}

/** The desktop's sample title card under another [id] and [name], as a reply body. */
internal fun cardJson(id: Int, name: String, year: Int = 1995): String =
    fixture("TitleCard").replace("\"titleId\": 7", "\"titleId\": $id").replace("\"Heat\"", "\"$name\"")
        .replace("\"year\": 1995", "\"year\": $year")
