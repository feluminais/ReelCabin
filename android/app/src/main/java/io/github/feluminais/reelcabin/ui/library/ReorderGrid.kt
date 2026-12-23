package io.github.feluminais.reelcabin.ui.library

import androidx.compose.animation.core.Animatable
import androidx.compose.animation.core.VectorConverter
import androidx.compose.foundation.gestures.detectDragGesturesAfterLongPress
import androidx.compose.foundation.gestures.scrollBy
import androidx.compose.foundation.layout.PaddingValues
import androidx.compose.foundation.layout.calculateStartPadding
import androidx.compose.foundation.lazy.grid.LazyGridItemInfo
import androidx.compose.foundation.lazy.grid.LazyGridItemScope
import androidx.compose.foundation.lazy.grid.LazyGridState
import androidx.compose.foundation.lazy.grid.items
import androidx.compose.foundation.lazy.grid.rememberLazyGridState
import androidx.compose.material3.MaterialTheme
import androidx.compose.material3.Text
import androidx.compose.runtime.Composable
import androidx.compose.runtime.LaunchedEffect
import androidx.compose.runtime.Stable
import androidx.compose.runtime.getValue
import androidx.compose.runtime.mutableStateOf
import androidx.compose.runtime.remember
import androidx.compose.runtime.rememberCoroutineScope
import androidx.compose.runtime.rememberUpdatedState
import androidx.compose.runtime.setValue
import androidx.compose.runtime.snapshotFlow
import androidx.compose.runtime.withFrameNanos
import androidx.compose.ui.Modifier
import androidx.compose.ui.geometry.Offset
import androidx.compose.ui.geometry.Rect
import androidx.compose.ui.graphics.graphicsLayer
import androidx.compose.ui.hapticfeedback.HapticFeedbackType
import androidx.compose.ui.input.pointer.pointerInput
import androidx.compose.ui.platform.LocalDensity
import androidx.compose.ui.platform.LocalHapticFeedback
import androidx.compose.ui.platform.LocalLayoutDirection
import androidx.compose.ui.res.stringResource
import androidx.compose.ui.semantics.CustomAccessibilityAction
import androidx.compose.ui.semantics.customActions
import androidx.compose.ui.semantics.semantics
import androidx.compose.ui.unit.dp
import androidx.compose.ui.unit.toOffset
import androidx.compose.ui.unit.toSize
import androidx.compose.ui.zIndex
import io.github.feluminais.reelcabin.R
import kotlinx.coroutines.CoroutineScope
import kotlinx.coroutines.flow.collectLatest
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.launch

/**
 * Lets a viewer hold an item of a lazy grid and drag it to another place. The item follows the finger, the others make
 * room, and near the top or bottom edge the grid scrolls. Only items whose key is in [order] take part.
 *
 * Positions are the grid's own: an item's offset, which leaves out the content padding.
 */
@Stable
private class ReorderState(val grid: LazyGridState, private val scope: CoroutineScope, keys: List<Int>) {
    /** The keys as they stand now, with the dragged one where it would land. */
    var order: List<Int> by mutableStateOf(keys)

    private var dragged: Int? by mutableStateOf(null)

    // Where the dragged item is drawn, and the one just dropped on its way to its place.
    private var corner by mutableStateOf(Offset.Zero)
    private var landing: Int? by mutableStateOf(null)
    private val rest = Animatable(Offset.Zero, Offset.VectorConverter)

    val dragging: Boolean
        get() = dragged != null

    fun isUp(key: Int): Boolean = key == dragged || key == landing

    /** How far from its place in the grid the item is drawn. Read it while drawing: it changes with every move. */
    fun shift(key: Int): Offset = when (key) {
        dragged -> placeOf(key)?.let { corner - it.offset.toOffset() } ?: Offset.Zero
        landing -> rest.value
        else -> Offset.Zero
    }

    fun pickUp(at: Offset): Boolean {
        val item = grid.layoutInfo.visibleItemsInfo.firstOrNull { it.key in order && at in it.bounds() } ?: return false
        dragged = item.key as Int
        corner = item.offset.toOffset()
        return true
    }

    fun drag(by: Offset) {
        if (dragged == null) return
        corner += by
        makeRoom()
    }

    /** Ends the drag. The item glides from under the finger into its place. */
    fun drop() {
        val key = dragged ?: return
        val from = shift(key)
        scope.launch {
            rest.snapTo(from)
            landing = key
            dragged = null
            rest.animateTo(Offset.Zero)
            if (landing == key) landing = null
        }
    }

    /** Moves the item [key] [by] places without a drag. False at either end. */
    fun step(key: Int, by: Int): Boolean {
        val at = order.indexOf(key)
        if (at < 0 || at + by !in order.indices) return false
        order = order.moved(at, at + by)
        return true
    }

    /** Scrolls while an item is held at the grid's top or bottom edge. Without a drag it only waits for one. */
    suspend fun scrollAtEdges(edge: Float) {
        snapshotFlow { dragging }.collectLatest { if (it) followEdges(edge) }
    }

    private suspend fun followEdges(edge: Float) {
        while (true) {
            withFrameNanos {}
            val by = pastEdge(edge).coerceIn(-edge, edge) / EDGE_FRAMES
            if (by != 0f && grid.scrollBy(by) != 0f) makeRoom()
        }
    }

    // How far the held item reaches into the [edge] at the grid's top, as a negative number, or at its bottom.
    private fun pastEdge(edge: Float): Float {
        val height = dragged?.let(::placeOf)?.size?.height ?: return 0f
        val info = grid.layoutInfo
        val above = info.viewportStartOffset + edge - corner.y
        val below = corner.y + height - (info.viewportEndOffset - edge)
        return when {
            above > 0 -> -above
            below > 0 -> below
            else -> 0f
        }
    }

    private fun makeRoom() {
        val key = dragged ?: return
        val size = placeOf(key)?.size ?: return
        val center = corner + Offset(size.width / 2f, size.height / 2f)
        val target = grid.layoutInfo.visibleItemsInfo.firstOrNull { it.key != key && it.key in order && center in it.bounds() } ?: return
        // The grid keeps its place by the first item's key. When that one moves, the page would jump after it.
        val first = grid.firstVisibleItemIndex
        val firstKey = grid.layoutInfo.visibleItemsInfo.firstOrNull { it.index == first }?.key
        if (firstKey == key || firstKey == target.key) grid.requestScrollToItem(first, grid.firstVisibleItemScrollOffset)
        order = order.moved(order.indexOf(key), order.indexOf(target.key))
    }

    private fun placeOf(key: Int): LazyGridItemInfo? = grid.layoutInfo.visibleItemsInfo.firstOrNull { it.key == key }

    private fun LazyGridItemInfo.bounds() = Rect(offset.toOffset(), size.toSize())

    private companion object {
        // An item held right at the edge scrolls the edge's own height in this many frames.
        const val EDGE_FRAMES = 6f
    }
}

/** [items] as a grid of cards where each can be held and dragged. Every drop tells [onReorder] the new order. */
@Composable
internal fun <T> ReorderGrid(
    items: List<T>,
    id: (T) -> Int,
    padding: PaddingValues,
    onReorder: (List<Int>) -> Unit,
    modifier: Modifier = Modifier,
    item: @Composable (item: T, placed: Modifier) -> Unit,
) {
    val byId = remember(items) { items.associateBy(id) }
    val state = rememberReorderState(byId.keys.toList())
    val haptics = LocalHapticFeedback.current
    val drop by rememberUpdatedState(onReorder)
    val direction = LocalLayoutDirection.current
    val earlier = stringResource(R.string.reorder_earlier)
    val later = stringResource(R.string.reorder_later)
    val start = with(LocalDensity.current) { padding.plusSpace(GRID_EDGE).calculateStartPadding(direction).toPx() }
    val drags = Modifier.pointerInput(state, start) {
        var before = emptyList<Int>()
        val end = {
            state.drop()
            if (state.order != before) drop(state.order)
        }
        detectDragGesturesAfterLongPress(
            onDragStart = { at ->
                before = state.order
                // From the touch's place in the grid's box to the items' own positions.
                if (state.pickUp(Offset(at.x - start, at.y + state.grid.layoutInfo.viewportStartOffset))) {
                    haptics.performHapticFeedback(HapticFeedbackType.LongPress)
                }
            },
            onDrag = { change, by ->
                change.consume()
                state.drag(by)
            },
            onDragEnd = end,
            onDragCancel = end,
        )
    }
    CardGrid(padding, modifier.then(drags), state.grid, scrolls = !state.dragging) {
        wide(HINT) {
            Text(
                stringResource(R.string.reorder_hint),
                style = MaterialTheme.typography.bodyMedium,
                color = MaterialTheme.colorScheme.onSurfaceVariant,
            )
        }
        items(state.order, key = { it }, contentType = { ITEM }) { key ->
            byId[key]?.let {
                val placed = Modifier.reorderItem(this, state, key).semantics {
                    fun step(by: Int) = state.step(key, by).also { moved -> if (moved) drop(state.order) }
                    customActions = listOf(CustomAccessibilityAction(earlier) { step(-1) }, CustomAccessibilityAction(later) { step(1) })
                }
                item(it, placed)
            }
        }
    }
}

/** For items with these [keys], in their order until one is dragged. */
@Composable
private fun rememberReorderState(keys: List<Int>): ReorderState {
    val grid = rememberLazyGridState()
    val scope = rememberCoroutineScope()
    val state = remember(grid, scope) { ReorderState(grid, scope, keys) }
    // What the server says now is the order, but not under a finger that is still moving an item.
    LaunchedEffect(state, keys) {
        snapshotFlow { state.dragging }.first { !it }
        state.order = keys
    }
    val edge = with(LocalDensity.current) { SCROLL_EDGE.toPx() }
    LaunchedEffect(state, edge) { state.scrollAtEdges(edge) }
    return state
}

/** On an item of the grid that [state] reorders: drawn where it is dragged, and sliding to its place when another one moves. */
private fun Modifier.reorderItem(scope: LazyGridItemScope, state: ReorderState, key: Int): Modifier = if (state.isUp(key)) {
    zIndex(1f).graphicsLayer {
        val shift = state.shift(key)
        translationX = shift.x
        translationY = shift.y
        val scale = if (state.dragging) LIFTED else 1f
        scaleX = scale
        scaleY = scale
    }
} else {
    with(scope) { animateItem() }
}

private fun <T> List<T>.moved(from: Int, to: Int): List<T> = toMutableList().apply { add(to, removeAt(from)) }

private val SCROLL_EDGE = 72.dp
private const val HINT = "hint"
private const val ITEM = "item"
private const val LIFTED = 1.05f
