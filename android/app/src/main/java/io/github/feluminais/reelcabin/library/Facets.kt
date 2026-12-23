package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.PersonRef
import io.github.feluminais.reelcabin.net.TitleCard
import java.text.Normalizer
import java.util.Locale

/**
 * The people credited in [titles] whose name matches [query], best match first, then the most credited. With
 * [directing], only those who directed.
 *
 * Keep in step with Facets.cs: the shortest text that finds a person or a genre, and whole names before the start of
 * a name before the start of a word.
 */
internal fun findPeople(titles: List<TitleCard>, query: String, limit: Int, directing: Boolean = false): List<SearchPerson> {
    val typed = query.folded()
    if (typed.length < MIN_PERSON_LENGTH) return emptyList()
    val found = mutableMapOf<String, SearchPerson>()
    titles.forEach { title ->
        val facts = title.facts ?: return@forEach
        val here = mutableSetOf<String>()
        fun add(person: PersonRef, department: String) {
            if (rankOf(typed, person.name) == null) return
            val key = if (person.id > 0) person.id.toString() else person.name.folded()
            val before = found[key]
            // Once per title, for someone who directed the film they are in.
            val more = if (here.add(key)) 1 else 0
            found[key] = before?.copy(inLibrary = before.inLibrary + more)
                ?: SearchPerson(person.id, person.name, department, inLibrary = 1)
        }
        if (!directing) facts.cast.forEach { add(it, ACTING) }
        facts.directors.forEach { add(it, DIRECTING) }
    }
    return found.values
        .sortedWith(compareBy<SearchPerson> { rankOf(typed, it.name) }.thenByDescending { it.inLibrary }.thenBy { it.name })
        .take(limit)
}

/** The genres among [genres] whose name matches [query], best match first. */
internal fun findGenres(genres: Iterable<String>, query: String, limit: Int): List<String> {
    val typed = query.folded()
    if (typed.length < MIN_GENRE_LENGTH) return emptyList()
    return genres
        .distinctBy { it.folded() }
        .mapNotNull { genre -> rankOf(typed, genre)?.let { genre to it } }
        .sortedWith(compareBy({ it.second }, { it.first }))
        .take(limit)
        .map { it.first }
}

/** Whether the title's facts credit this person, matched by TMDB's id, or by name when one side has no id. */
internal fun TitleCard.credits(id: Int, name: String): Boolean {
    val facts = facts ?: return false
    val folded = name.folded()
    return (facts.cast + facts.directors).any { person ->
        if (id > 0 && person.id > 0) person.id == id else person.name.folded() == folded
    }
}

internal fun TitleCard.hasGenre(genre: String): Boolean = facts?.genres.orEmpty().any { it.folded() == genre.folded() }

/** Lower case without accents, so "Amelie" finds "Amélie". */
internal fun String.folded(): String =
    Normalizer.normalize(trim(), Normalizer.Form.NFD).replace(ACCENTS, "").lowercase(Locale.ROOT)

// 0 for the whole name, 1 for its start, 2 for the start of a later word, null for no match.
private fun rankOf(typed: String, name: String): Int? {
    val folded = name.folded()
    return when {
        folded == typed -> 0
        folded.startsWith(typed) -> 1
        WORD_BREAK.findAll(folded).any { folded.startsWith(typed, it.range.last + 1) } -> 2
        else -> null
    }
}

private val ACCENTS = Regex("\\p{Mn}+")
private val WORD_BREAK = Regex("[\\s\\-'.]+")
private const val MIN_PERSON_LENGTH = 3
private const val MIN_GENRE_LENGTH = 2
internal const val ACTING = "Acting"
internal const val DIRECTING = "Directing"
