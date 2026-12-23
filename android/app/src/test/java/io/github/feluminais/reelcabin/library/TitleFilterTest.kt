package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.CardState
import io.github.feluminais.reelcabin.net.PersonRef
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleFacts
import io.github.feluminais.reelcabin.net.TitleKind
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

/** The cases of TitleFilterTests.cs: both ends filter alike. */
class TitleFilterTest {
    private val heat = FilterSubject(
        "Héat: Redux",
        TitleKind.Movie,
        1995,
        8.2,
        TitleFacts(listOf("Crime", "Drama"), listOf(PersonRef(1, "Al Pacino")), listOf(PersonRef(2, "Michael Mann")), "en", 170),
        downloaded = true,
        seen = Seen.Unwatched,
    )
    private val unknown = FilterSubject("Home video", TitleKind.Movie)

    @Test
    fun EveryFieldThatIsSet_MustMatch() {
        val cases = listOf(
            TitleFilter() to true,
            TitleFilter(text = "heat red") to true,
            TitleFilter(text = "cold") to false,
            TitleFilter(kind = TitleKind.Show) to false,
            TitleFilter(genre = "crime") to true,
            TitleFilter(genre = "Comedy") to false,
            TitleFilter(actor = "al pacino") to true,
            TitleFilter(actor = "Michael Mann") to false,
            TitleFilter(director = "Michael Mann") to true,
            TitleFilter(decade = 1990) to true,
            TitleFilter(decade = 2000) to false,
            TitleFilter(yearFrom = 1990, yearTo = 1999) to true,
            TitleFilter(yearFrom = 1996) to false,
            TitleFilter(yearTo = 1994) to false,
            TitleFilter(minRating = 8.0) to true,
            TitleFilter(minRating = 9.0) to false,
            TitleFilter(runtime = RuntimeBand.Over120) to true,
            TitleFilter(runtime = RuntimeBand.UpTo120) to false,
            TitleFilter(language = "en") to true,
            TitleFilter(language = "fr") to false,
            TitleFilter(genre = "Crime", decade = 2000) to false,
        )

        cases.forEach { (filter, expected) -> assertEquals(expected, filter.matches(heat), "$filter") }
    }

    @Test
    fun AnUnknownValue_DoesNotMatchAFilterOnIt() {
        val asking = listOf(
            TitleFilter(minRating = 1.0),
            TitleFilter(decade = 0),
            TitleFilter(yearTo = 2100),
            TitleFilter(genre = "Drama"),
            TitleFilter(actor = "Al Pacino"),
            TitleFilter(runtime = RuntimeBand.UpTo30),
            TitleFilter(language = "en"),
            TitleFilter(seen = Seen.Unwatched),
        )

        asking.forEach { assertFalse(it.matches(unknown), "$it") }
        assertTrue(TitleFilter(text = "home").matches(unknown))
    }

    @Test
    fun AnOnlineTitle_MatchesOnlyWhatTheSearchTells() {
        val dune = SearchCandidate(42, TitleKind.Movie, "Dune", year = 2010, popularity = 0.0, rating = 8.0).subject()

        assertTrue(TitleFilter(text = "dune", kind = TitleKind.Movie, decade = 2010, minRating = 8.0).matches(dune))
        assertFalse(TitleFilter(genre = "Drama").matches(dune))
        assertFalse(TitleFilter(downloadedOnly = true).matches(dune))
        assertFalse(TitleFilter(seen = Seen.Unwatched).matches(dune))
    }

    @Test
    fun Downloaded_LeavesOutTitlesNotOnThisPhone() {
        assertTrue(TitleFilter(downloadedOnly = true).matches(heat))
        assertFalse(TitleFilter(downloadedOnly = true).matches(heat.copy(downloaded = false)))
    }

    @Test
    fun ACard_IsUnwatchedStartedOrWatched() {
        val card = TitleCard(1, TitleKind.Movie, "Heat", offline = false, hidden = false, missing = false, dateAdded = "2026-01-01")
        val state = CardState(
            canPlay = true,
            resumes = false,
            anyWatched = false,
            allWatched = false,
            onDisk = true,
            hiddenByEdit = false,
        )

        assertEquals(Seen.Unwatched, card.subject().seen)
        assertEquals(Seen.Unwatched, card.copy(state = state).subject().seen)
        assertEquals(Seen.Started, card.copy(state = state.copy(resumes = true)).subject().seen)
        assertEquals(Seen.Started, card.copy(state = state.copy(anyWatched = true)).subject().seen)
        assertEquals(Seen.Watched, card.copy(state = state.copy(anyWatched = true), watched = true).subject().seen)
    }

    @Test
    fun TheCount_LeavesOutTheTextAndTheYears() {
        assertEquals(0, TitleFilter(text = "heat", yearFrom = 1990, yearTo = 1999).count)
        assertEquals(3, TitleFilter(genre = "Crime", seen = Seen.Started, downloadedOnly = true).count)
    }

    @Test
    fun TheOptions_AreWhatSomeTitleHas_InOrder() {
        val amelie = FilterSubject(
            "Amélie",
            TitleKind.Movie,
            2001,
            facts = TitleFacts(
                listOf("Romance", "crime"),
                listOf(PersonRef(3, "Émilie Dequenne"), PersonRef(4, "Zoe Kazan")),
                emptyList(),
                "fr",
            ),
        )
        val russian = FilterSubject("Stalker", TitleKind.Movie, 1979, facts = TitleFacts(emptyList(), emptyList(), emptyList(), "ru"))

        val options = FilterOptions.of(listOf(heat, amelie, unknown, russian))

        assertEquals(listOf("Crime", "Drama", "Romance"), options.genres)
        assertEquals(listOf("Al Pacino", "Émilie Dequenne", "Zoe Kazan"), options.actors)
        assertEquals(listOf("Michael Mann"), options.directors)
        assertEquals(listOf(2000, 1990, 1970), options.decades)
        assertEquals(listOf("en", "fr"), options.languages)
    }

    @Test
    fun ALanguage_IsNamedInEnglish() {
        assertEquals("French", TitleFilter.languageName("fr"))
        assertEquals("qqq", TitleFilter.languageName("qqq"))
    }

    @Test
    fun Words_IgnoreAccentsPunctuationAndALeadingThe() {
        assertEquals("matrix and co", "The Matrix & Co.".words())
        assertEquals("oceans eleven", "Ocean’s  Eleven".words())
    }
}
