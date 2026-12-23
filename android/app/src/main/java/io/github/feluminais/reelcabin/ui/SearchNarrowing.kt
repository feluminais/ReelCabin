package io.github.feluminais.reelcabin.ui

import androidx.compose.runtime.Stable
import io.github.feluminais.reelcabin.library.FilterEntry
import io.github.feluminais.reelcabin.library.SearchFilters
import io.github.feluminais.reelcabin.library.SearchPerson

/** A search's filters, the one being typed in the field's place, and what changes them. */
@Stable
public class SearchNarrowing(
    public val filters: SearchFilters = SearchFilters(),
    public val entry: FilterEntry? = null,
    public val entryText: String = "",
    public val onOpen: (FilterEntry) -> Unit = {},
    public val onType: (String) -> Unit = {},
    public val onAdd: () -> Unit = {},
    public val onPick: (SearchPerson) -> Unit = {},
    public val onClose: () -> Unit = {},
    public val onChange: (SearchFilters) -> Unit = {},
    public val onBrowse: () -> Unit = {},
)
