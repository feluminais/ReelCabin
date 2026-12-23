package io.github.feluminais.reelcabin.ui

import android.content.res.Configuration
import androidx.compose.material3.Surface
import androidx.compose.runtime.Composable
import androidx.compose.ui.tooling.preview.Preview
import io.github.feluminais.reelcabin.library.BrowseState
import io.github.feluminais.reelcabin.library.BrowseTarget
import io.github.feluminais.reelcabin.library.BrowseTitle
import io.github.feluminais.reelcabin.library.FilterEntry
import io.github.feluminais.reelcabin.library.SearchFilters
import io.github.feluminais.reelcabin.library.SearchHit
import io.github.feluminais.reelcabin.library.SearchPerson
import io.github.feluminais.reelcabin.library.SearchResults
import io.github.feluminais.reelcabin.library.TitleFilter
import io.github.feluminais.reelcabin.net.PersonDetails
import io.github.feluminais.reelcabin.net.SearchCandidate
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.ui.library.OnlineTitleDetails
import io.github.feluminais.reelcabin.ui.theme.ReelCabinTheme

// Search with everything it finds, and the pages of a person and a genre. Previews double as the screenshot tests' cases.

internal val previewPerson: PersonDetails = PersonDetails(
    id = 1158,
    name = "Al Pacino",
    department = "Acting",
    birthday = "1940-04-25",
    birthplace = "New York City, New York, USA",
    biography = "An American actor and filmmaker. In a career spanning over five decades he has received many awards, " +
        "and he is known for his intense performances on stage and screen, in crime films above all, where he played " +
        "gangsters and the detectives who chase them.",
)

internal val previewOnline: SearchCandidate = online(111, "Scarface", 1983, "Tony Montana").copy(
    imdbRating = 8.3,
    tmdbRating = 8.2,
    overview = "A refugee arrives in Miami and takes over a drug cartel.",
)

private fun online(id: Int, name: String, year: Int, role: String? = null) =
    SearchCandidate(id, TitleKind.Movie, name, year = year, popularity = 1.0, role = role)

private val person = BrowseState(
    library = listOf(
        BrowseTitle(previewCard(8, "The Insider", 1999), "Lowell Bergman"),
        BrowseTitle(previewCard(1, "Heat", 1995), "Vincent Hanna"),
    ),
    online = listOf(
        previewOnline,
        online(112, "Serpico", 1973, "Frank Serpico"),
        online(113, PREVIEW_LONG_NAME, 2007),
        online(114, "Insomnia", 2002),
    ),
    person = previewPerson,
    loading = false,
    lookingOnline = false,
)

@Composable
private fun Browse(target: BrowseTarget, state: BrowseState) {
    ReelCabinTheme {
        BrowseScreen(target, state, previewImages(), onOpen = {}, onRetry = {}, onFilter = {}, onBack = {})
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PersonPreview() {
    Browse(BrowseTarget.Person(1158, "Al Pacino"), person)
}

@Preview(showBackground = true, widthDp = 844, heightDp = 390, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun PersonLandscapePreview() {
    Browse(BrowseTarget.Person(1158, "Al Pacino"), person)
}

@Preview(showBackground = true, widthDp = 800, heightDp = 1280)
@Composable
internal fun PersonTabletPreview() {
    Browse(BrowseTarget.Person(1158, "Al Pacino"), person)
}

/** The server can't say who they are or what else they did: their library titles stay. */
@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun PersonOfflinePreview() {
    Browse(BrowseTarget.Person(1158, "Al Pacino"), BrowseState(person.library, loading = false, lookingOnline = false, onlineFailed = true))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun GenrePreview() {
    Browse(BrowseTarget.Genre("Crime"), person.copy(person = null))
}

private val narrowed = SearchFilters(SearchFilters.Director("Michael Mann", 638), 1990..1999)

@Preview(showBackground = true, widthDp = 360, heightDp = 640, fontScale = 1.3f)
@Composable
internal fun NarrowedPreview() {
    Browse(BrowseTarget.Search(narrowed, "heat"), person.copy(person = null, filter = TitleFilter(decade = 1990)))
}

@Composable
private fun SearchNarrowed(query: String, results: SearchResults, narrowing: SearchNarrowing) {
    ReelCabinTheme {
        SearchScreen(query, results, previewImages(), onQueryChange = {}, onOpen = {}, onBack = {}, narrowing = narrowing)
    }
}

@Preview(showBackground = true, widthDp = 390, heightDp = 400)
@Composable
internal fun SearchFilteredPreview() {
    SearchNarrowed("heat", SearchResults.Idle, SearchNarrowing(narrowed))
}

@Preview(showBackground = true, widthDp = 390, heightDp = 500, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun SearchDirectorPreview() {
    val found = SearchResults.Hits(emptyList(), listOf(SearchPerson(638, "Michael Mann", "Directing", inLibrary = 2)))
    SearchNarrowed("", found, SearchNarrowing(entry = FilterEntry.Director, entryText = "mann"))
}

@Preview(showBackground = true, widthDp = 330, heightDp = 300, fontScale = 1.3f)
@Composable
internal fun SearchYearsPreview() {
    SearchNarrowed("", SearchResults.Idle, SearchNarrowing(entry = FilterEntry.Years, entryText = "19901999"))
}

@Composable
private fun SearchAll(results: SearchResults) {
    ReelCabinTheme {
        SearchScreen("cri", results, previewImages(), onQueryChange = {}, onOpen = {}, onBack = {})
    }
}

private val everything = SearchResults.Hits(
    hits = listOf(SearchHit(2, TitleKind.Movie, "Crimson Tide", 1995, null)),
    people = listOf(
        SearchPerson(1, "Cristin Milioti", "Acting", inLibrary = 2),
        SearchPerson(2, "Armando Crispino", "Directing"),
    ),
    genres = listOf("Crime"),
    online = listOf(online(5, "Crimes of the Future", 2022), online(6, "Crimson Peak", 2015)),
)

@Preview(showBackground = true, widthDp = 390, heightDp = 844)
@Composable
internal fun SearchEverythingPreview() {
    SearchAll(everything)
}

@Preview(showBackground = true, widthDp = 844, heightDp = 390, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun SearchEverythingLandscapePreview() {
    SearchAll(everything)
}

@Preview(showBackground = true, widthDp = 390, heightDp = 844, uiMode = Configuration.UI_MODE_NIGHT_YES)
@Composable
internal fun SearchLookingOnlinePreview() {
    SearchAll(everything.copy(online = emptyList(), lookingOnline = true))
}

@Preview(showBackground = true, widthDp = 390)
@Composable
internal fun OnlineTitlePreview() {
    ReelCabinTheme { Surface { OnlineTitleDetails(previewOnline, previewImages()) } }
}
