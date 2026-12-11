package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.net.PersonRef
import io.github.feluminais.reelcabin.net.TitleCard
import io.github.feluminais.reelcabin.net.TitleFacts
import io.github.feluminais.reelcabin.ui.previewCard
import org.junit.Test
import kotlin.test.assertEquals
import kotlin.test.assertFalse
import kotlin.test.assertTrue

class FacetsTest {
    private val amelie = card(
        1,
        listOf("Romance", "Comedy"),
        cast = listOf(PersonRef(10, "Audrey Tautou")),
        directors = listOf(PersonRef(11, "Jean-Pierre Jeunet")),
    )
    private val alien = card(
        2,
        listOf("Horror", "Science Fiction"),
        cast = listOf(PersonRef(20, "Sigourney Weaver"), PersonRef(21, "Dominique Pinon")),
        directors = listOf(PersonRef(11, "Jean-Pierre Jeunet")),
    )
    private val titles = listOf(amelie, alien)

    @Test
    fun People_MatchTheStartOfAnyWord_CountedOncePerTitle() {
        val found = findPeople(titles, "jeu", 5).single()

        assertEquals(SearchPerson(11, "Jean-Pierre Jeunet", DIRECTING, inLibrary = 2), found)
        assertTrue(findPeople(titles, "eunet", 5).isEmpty())
        assertTrue(findPeople(titles, "je", 5).isEmpty())
    }

    @Test
    fun SomeoneWhoDirectsTheFilmTheyAreIn_CountsOnce() {
        val own = card(3, emptyList(), cast = listOf(PersonRef(5, "Ann Lee")), directors = listOf(PersonRef(5, "Ann Lee")))

        assertEquals(1, findPeople(listOf(own), "ann lee", 5).single().inLibrary)
    }

    @Test
    fun Genres_PutTheStartOfTheNameFirst_AndListEachOnce() {
        assertEquals(listOf("Fiction", "Science Fiction"), findGenres(listOf("Science Fiction", "Fiction", "fiction"), "fic", 5))
    }

    @Test
    fun ATitleCreditsAPerson_ById_OrByNameWhenAnIdIsMissing() {
        assertTrue(amelie.credits(10, "someone else"))
        assertFalse(amelie.credits(99, "Audrey Tautou"))
        assertTrue(amelie.credits(0, "audrey TAUTOU"))
        assertTrue(alien.hasGenre("horror"))
    }

    @Test
    fun AccentsDontMatter() = assertEquals("amelie", " Amélie".folded())

    private fun card(id: Int, genres: List<String>, cast: List<PersonRef>, directors: List<PersonRef>): TitleCard =
        previewCard(id, "Title $id", 2000 + id).copy(facts = TitleFacts(genres, cast, directors))
}
