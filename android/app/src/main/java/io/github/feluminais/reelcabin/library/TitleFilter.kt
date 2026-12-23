package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.PersonRef
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleFacts
import io.github.feluminais.reelcabin.net.TitleKind
import java.util.Locale

/** How far a title has been watched. Each title is in exactly one. */
public enum class Seen { Unwatched, Started, Watched }

/** [minutes] is the longest that fits. Null for the last, which takes every longer title. */
public enum class RuntimeBand(public val minutes: Int?) {
    UpTo30(30),
    UpTo60(60),
    UpTo90(90),
    UpTo120(120),
    Over120(null),
    ;

    internal fun holds(runtime: Int): Boolean = if (minutes == null) runtime > MAX_BAND else runtime <= minutes

    private companion object {
        const val MAX_BAND = 120
    }
}

/** What a filter looks at. [downloaded]: to this phone. [seen] is null where nobody knows. */
public data class FilterSubject(
    val name: String,
    val kind: TitleKind,
    val year: Int? = null,
    val rating: Double? = null,
    val facts: TitleFacts? = null,
    val downloaded: Boolean = false,
    val seen: Seen? = null,
)

internal fun TitleCard.subject(downloaded: Boolean = false): FilterSubject = FilterSubject(
    name,
    kind,
    year,
    rating,
    facts,
    downloaded,
    seen = when {
        watched -> Seen.Watched
        state?.anyWatched == true || state?.resumes == true -> Seen.Started
        else -> Seen.Unwatched
    },
)

internal fun SearchCandidate.subject(): FilterSubject = FilterSubject(name, kind, year, rating)

/**
 * The filters of a page of posters. A null field filters nothing, and all the others must match. A title whose year,
 * rating, facts or watched state is unknown doesn't match a filter that asks about it.
 *
 * Keep in step with TitleFilter.cs.
 *
 * @param text part of the name, ignoring case, accents and punctuation.
 * @param decade its first year, such as 1990.
 * @param language an ISO 639-1 code.
 * @param yearFrom the first included year, and [yearTo] the last.
 */
public data class TitleFilter(
    val text: String? = null,
    val kind: TitleKind? = null,
    val genre: String? = null,
    val actor: String? = null,
    val director: String? = null,
    val decade: Int? = null,
    val minRating: Double? = null,
    val runtime: RuntimeBand? = null,
    val language: String? = null,
    val downloadedOnly: Boolean = false,
    val seen: Seen? = null,
    val yearFrom: Int? = null,
    val yearTo: Int? = null,
) {
    /** How many of the Filters sheet's entries are on. */
    val count: Int
        get() = listOfNotNull(kind, genre, actor, director, decade, minRating, runtime, language, seen).size +
            if (downloadedOnly) 1 else 0

    /** With all of them off. The text and the years stay. */
    internal fun cleared(): TitleFilter = TitleFilter(text = text, yearFrom = yearFrom, yearTo = yearTo)

    public fun matches(subject: FilterSubject): Boolean =
        (kind == null || subject.kind == kind) &&
            (!downloadedOnly || subject.downloaded) &&
            (seen == null || subject.seen == seen) &&
            matchesYear(subject.year) &&
            (minRating == null || (subject.rating ?: 0.0) >= minRating) &&
            matchesFacts(subject.facts) &&
            matchesText(subject.name)

    private fun matchesYear(year: Int?): Boolean =
        (decade == null || decadeOf(year) == decade) &&
            (yearFrom == null || (year != null && year >= yearFrom)) &&
            (yearTo == null || (year != null && year <= yearTo))

    private fun matchesFacts(facts: TitleFacts?): Boolean =
        (genre == null || facts?.genres.orEmpty().any { it.equals(genre, ignoreCase = true) }) &&
            (actor == null || facts?.cast.has(actor)) &&
            (director == null || facts?.directors.has(director)) &&
            (language == null || facts?.language.equals(language, ignoreCase = true)) &&
            (runtime == null || facts?.runtimeMin?.let(runtime::holds) == true)

    private fun matchesText(name: String): Boolean {
        if (text.isNullOrBlank()) return true
        if (name.contains(text.trim(), ignoreCase = true)) return true
        val typed = text.words()
        return typed.isNotEmpty() && name.words().contains(typed)
    }

    public companion object {
        internal fun decadeOf(year: Int?): Int? = year?.let { it / DECADE * DECADE }

        /** The English name of an ISO 639-1 code, or the code itself when Android doesn't know it. */
        internal fun languageName(code: String): String = Locale.forLanguageTag(code).getDisplayLanguage(Locale.ENGLISH).ifEmpty { code }

        private const val DECADE = 10
    }
}

/** What the filter lists offer: only values that some listed title has. [languages] are codes, in the order of their names. */
public data class FilterOptions(
    val genres: List<String> = emptyList(),
    val actors: List<String> = emptyList(),
    val directors: List<String> = emptyList(),
    val decades: List<Int> = emptyList(),
    val languages: List<String> = emptyList(),
) {
    public companion object {
        /**
         * Cheap enough for a few thousand titles, but not for the main thread. Keep in step with FilterOptions.From in
         * FilterBarViewModel.cs.
         */
        internal fun of(subjects: List<FilterSubject>): FilterOptions {
            val facts = subjects.mapNotNull { it.facts }
            return FilterOptions(
                genres = facts.flatMap { it.genres }.named(),
                actors = facts.flatMap { it.cast }.map { it.name }.named(),
                directors = facts.flatMap { it.directors }.map { it.name }.named(),
                decades = subjects.mapNotNull { TitleFilter.decadeOf(it.year) }.distinct().sortedDescending(),
                languages = facts.mapNotNull { it.language?.lowercase(Locale.ROOT) }
                    .distinct()
                    .filterNot { it == "ru" }
                    .sortedByName(TitleFilter::languageName),
            )
        }

        private fun List<String>.named(): List<String> = distinctBy { it.lowercase(Locale.ROOT) }.sortedByName { it }
    }
}

private fun List<PersonRef>?.has(name: String): Boolean = orEmpty().any { it.name.equals(name, ignoreCase = true) }

// Keep in step with TitleNormalizer.cs.
internal fun String.words(): String = folded()
    .replace("&", " and ")
    .replace(APOSTROPHES, "")
    .replace(NOT_WORD, " ")
    .trim()
    .removePrefix("the ")

private val APOSTROPHES = Regex("['’‘`ʼ]")
private val NOT_WORD = Regex("[^\\p{L}\\p{N}]+")
