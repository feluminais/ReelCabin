package io.github.feluminais.reelcabin.ui

import io.github.feluminais.reelcabin.library.CollectionSort
import io.github.feluminais.reelcabin.net.CollectionView

/** What the collection pages do. [connected]: the server is there to take a change. Without it every edit is off and says so. */
public class CollectionEdits(
    public val connected: Boolean,
    public val onNew: () -> Unit,
    public val onRename: (CollectionView) -> Unit,
    public val onDelete: (CollectionView) -> Unit,
    public val onRemove: (collection: CollectionView, titleId: Int) -> Unit,
    public val onFolderColor: (CollectionView) -> Unit,
    public val order: CollectionOrder,
)

/** How the pages put the collections, and the titles of one, in order. */
public class CollectionOrder(
    public val onSort: (CollectionSort) -> Unit,
    public val onReorder: (collectionIds: List<Int>) -> Unit,
    public val onReorderTitles: (collectionId: Int, titleIds: List<Int>) -> Unit,
)

/** The collections row on Home: every collection, and where its heading leads. */
public class HomeCollections(
    public val list: List<CollectionView>,
    public val edits: CollectionEdits,
    public val onOpen: (collectionId: Int) -> Unit,
    public val onOpenAll: () -> Unit,
)
