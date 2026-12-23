package io.github.feluminais.reelcabin.library

/** What the search field can take besides text, one at a time. */
public enum class FilterEntry { Director, Year, Years }

/** The filters a search is narrowed by. [years] is one year when both its ends are the same. */
public data class SearchFilters(val director: Director? = null, val years: IntRange? = null) {
    /** [id] is TMDB's, or 0 for a director known only by name. */
    public data class Director(val name: String, val id: Int = 0)

    val isEmpty: Boolean
        get() = director == null && years == null

    /** The titles of these filters whose name has [text] in it. */
    internal fun titles(text: String): TitleFilter = TitleFilter(
        text = text.trim().takeIf { it.isNotEmpty() },
        director = director?.name,
        yearFrom = years?.first,
        yearTo = years?.last,
    )

    internal companion object {
        /** The year or years typed as [digits], or null while they aren't whole years in order. */
        fun yearsOf(entry: FilterEntry, digits: String): IntRange? {
            val years = digits.chunked(YEAR_LENGTH).map { it.toInt() }
            val asked = if (entry == FilterEntry.Years) 2 else 1
            if (years.size != asked || years.any { it !in YEARS } || years.first() > years.last()) return null
            return years.first()..years.last()
        }

        const val YEAR_LENGTH = 4

        // Keep in step with TryYear in SearchPaletteViewModel.cs.
        val YEARS = 1870..2100
    }
}
