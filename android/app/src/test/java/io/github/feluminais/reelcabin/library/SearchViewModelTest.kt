package io.github.feluminais.reelcabin.library

import io.github.feluminais.reelcabin.TestViewModels
import io.github.feluminais.reelcabin.net.OnlineState
import io.github.feluminais.reelcabin.net.PersonCandidate
import io.github.feluminais.reelcabin.net.PersonRef
import io.github.feluminais.reelcabin.net.TitleFacts
import io.github.feluminais.reelcabin.net.TitleKind
import io.github.feluminais.reelcabin.net.fixture
import io.github.feluminais.reelcabin.net.fixtureList
import io.github.feluminais.reelcabin.ui.previewCard
import kotlinx.coroutines.Dispatchers
import kotlinx.coroutines.ExperimentalCoroutinesApi
import kotlinx.coroutines.flow.first
import kotlinx.coroutines.test.TestScope
import kotlinx.coroutines.test.UnconfinedTestDispatcher
import kotlinx.coroutines.test.advanceTimeBy
import kotlinx.coroutines.test.currentTime
import kotlinx.coroutines.test.resetMain
import kotlinx.coroutines.test.runTest
import kotlinx.coroutines.test.setMain
import okhttp3.mockwebserver.MockResponse
import org.junit.After
import org.junit.Before
import org.junit.Test
import java.util.concurrent.CountDownLatch
import java.util.concurrent.TimeUnit
import kotlin.test.assertEquals
import kotlin.test.assertTrue
import kotlin.time.Duration.Companion.milliseconds
import io.github.feluminais.reelcabin.net.SearchResults as ServerSearchResults

// setMain and UnconfinedTestDispatcher are the test library's way to run viewModelScope. Both are still marked experimental.
@OptIn(ExperimentalCoroutinesApi::class)
class SearchViewModelTest {
    private val main = UnconfinedTestDispatcher()
    private val libraries = mutableListOf<TestLibrary>()

    private val viewModels = TestViewModels()

    @Before
    fun setUp() {
        Dispatchers.setMain(main)
    }

    @After
    fun tearDown() {
        viewModels.clear()
        Dispatchers.resetMain()
        libraries.forEach(TestLibrary::close)
    }

    @Test
    fun Search_DebouncesAndShowsHits() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        var askedAt = 0L
        test.routes.on("search/local") {
            askedAt = currentTime
            json(fixtureList("TitleCard"))
        }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("h")
        advanceTimeBy(100.milliseconds)
        vm.onQueryChanged("he")
        advanceTimeBy(100.milliseconds)
        vm.onQueryChanged("heat")

        assertEquals("heat", vm.query)
        assertEquals(SearchResults.Searching, vm.results.value)
        val hits = vm.results.first { it is SearchResults.Hits } as SearchResults.Hits
        // Asked only once typing had paused: 200 ms of typing, then the pause.
        assertEquals(500, askedAt)
        assertEquals(listOf(SearchHit(7, TitleKind.Movie, "Heat", 1995, "/heat.jpg")), hits.hits)
        assertEquals(1, test.routes.count("search/local"))
        assertEquals("heat", test.routes.last("search/local").requestUrl?.queryParameter("q"))
    }

    @Test
    fun Search_NoHits_SaysSo_AndClearingAsksNothing() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("search/local") { json("[]") }
            .on("search") { json("""{"library":[],"online":[],"state":0}""") }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("zzz")
        vm.results.first { it == SearchResults.NoMatches }

        vm.onQueryChanged(" ")

        assertEquals(SearchResults.Idle, vm.results.value)
        assertEquals(1, test.routes.count("search/local"))
    }

    @Test
    fun Search_WithNoHitsHere_AndNoAnswerOnline_SaysTheOnlineSearchFailed() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("search/local") { json("[]") }
            .on("search") { MockResponse().setResponseCode(503).setBody("""{"code":"Busy"}""") }
            .on("search") { json("""{"library":[],"online":[],"state":6}""") }
        val vm = viewModels.add(SearchViewModel(test.library))

        // First the server refuses, then it answers that TMDB failed.
        for (query in listOf("zzz", "zzzz")) {
            vm.onQueryChanged(query)
            val shown = vm.results.first { it != SearchResults.Idle && it != SearchResults.Searching }
            assertEquals(SearchResults.Hits(emptyList(), onlineFailed = true), shown)
        }
    }

    @Test
    fun ClearingWhileTheOnlineAnswerIsOnItsWay_LeavesNothingShown() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        val answer = CountDownLatch(1)
        test.routes.on("search/local") { json(fixtureList("TitleCard")) }
            .on("search") {
                answer.await(5, TimeUnit.SECONDS)
                json(fixture("SearchResults"))
            }
        val vm = viewModels.add(SearchViewModel(test.library))
        vm.onQueryChanged("heat")
        vm.results.first { it is SearchResults.Hits }
        eventually { test.routes.count("search") == 1 }

        vm.onQueryChanged("")
        answer.countDown()
        // The next search's answer comes after the late one.
        vm.onQueryChanged("heat")
        vm.results.first { it is SearchResults.Hits && !it.lookingOnline }
        vm.onQueryChanged("")

        assertEquals(SearchResults.Idle, vm.results.value)
    }

    @Test
    fun Search_AddsPeopleGenresAndOnlineTitles_OnceTheServerHasThem() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        // The library's card credits Al Pacino. TMDB's answer has his photo, and a title the library doesn't have.
        test.routes.on("titles") { json(fixtureList("TitleCard")) }.on("titles") { json("[]") }
            .on("search/local") { json("[]") }
            .on("search") { json(fixture("SearchResults").replace("\"libraryTitleId\": 7", "\"libraryTitleId\": null")) }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("pacino")
        val first = vm.results.first { it is SearchResults.Hits } as SearchResults.Hits
        assertEquals(listOf(SearchPerson(1158, "Al Pacino", "Acting", inLibrary = 1)), first.people)
        assertTrue(first.lookingOnline)

        val all = vm.results.first { it is SearchResults.Hits && !it.lookingOnline } as SearchResults.Hits
        assertEquals(listOf(SearchPerson(1158, "Al Pacino", "Acting", "/al.jpg", inLibrary = 1)), all.people)
        assertEquals(listOf("Heat"), all.online.map { it.name })

        vm.onQueryChanged("cri")
        val genres = vm.results.first { it is SearchResults.Hits && !it.lookingOnline } as SearchResults.Hits
        assertEquals(listOf("Crime"), genres.genres)
    }

    // TMDB can know a title by a name the library doesn't show.
    // Everyone credited in thousands of titles, for each pause in typing.
    @Test
    fun TheLibrarysPeople_AreLookedUpOffTheMainThread() = runTest(main) {
        val work = CountingDispatcher()
        val test = directors()
        test.routes.on("search/local") { json("[]") }
        val vm = viewModels.add(SearchViewModel(test.library, work = work))

        vm.onEntryOpened(FilterEntry.Director)
        vm.onEntryChanged("mann")
        vm.results.first { it is SearchResults.Hits }
        assertTrue(work.used.getAndSet(0) > 0)

        vm.onEntryClosed()
        vm.onQueryChanged("mann")
        vm.results.first { it is SearchResults.Hits }
        assertTrue(work.used.get() > 0)
    }

    @Test
    fun Search_AnOnlineTitleTheLibraryHas_OpensInTheLibrary() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("search/local") { json("[]") }.on("search") { json(fixture("SearchResults")) }
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onQueryChanged("hitze")
        val found = vm.results.first { it is SearchResults.Hits && !it.lookingOnline } as SearchResults.Hits

        assertEquals(listOf(7), found.hits.map { it.titleId })
        assertTrue(found.online.isEmpty())
    }

    @Test
    fun ADirector_IsPickedFromThoseWhoDirect_AndTheQueryComesBack() = runTest(main) {
        val test = directors()
        val vm = viewModels.add(SearchViewModel(test.library))
        vm.onQueryChanged("heat")

        vm.onEntryOpened(FilterEntry.Director)
        assertEquals(SearchResults.Idle, vm.results.value)
        vm.onEntryChanged("mann")
        val found = vm.results.first { it is SearchResults.Hits && !it.lookingOnline } as SearchResults.Hits
        // Aimee Mann acts, so she isn't offered.
        assertEquals(listOf("Michael Mann", "Delbert Mann"), found.people.map { it.name })
        assertEquals("/mann.jpg", found.people[0].profilePath)

        vm.onDirectorPicked(found.people[0])
        assertEquals(null, vm.entry)
        assertEquals("heat", vm.query)
        assertEquals(SearchFilters(SearchFilters.Director("Michael Mann", 638)), vm.filters)
        assertEquals(SearchResults.Idle, vm.results.value)
    }

    @Test
    fun ATypedDirector_IsTheOneOfThatName_OrStaysAsTyped() = runTest(main) {
        val test = directors()
        val vm = viewModels.add(SearchViewModel(test.library))

        vm.onEntryOpened(FilterEntry.Director)
        vm.onEntryAdded()
        assertEquals(FilterEntry.Director, vm.entry)
        vm.onEntryChanged("delbert mann")
        vm.onEntryAdded()
        eventually { vm.entry == null }
        assertEquals(SearchFilters.Director("Delbert Mann", 2), vm.filters.director)

        vm.onEntryOpened(FilterEntry.Director)
        vm.onEntryChanged("mann")
        vm.onEntryAdded()
        eventually { vm.entry == null }
        assertEquals(SearchFilters.Director("mann"), vm.filters.director)
    }

    @Test
    fun Years_TakeDigitsOnly_AndOnlyYearsInOrder() {
        val vm = viewModels.add(SearchViewModel(TestLibrary(TestScope(main)).also(libraries::add).library))

        vm.onEntryOpened(FilterEntry.Year)
        vm.onEntryChanged("19x95 7")
        assertEquals("1995", vm.entryText)
        vm.onEntryAdded()
        assertEquals(1995..1995, vm.filters.years)

        vm.onEntryOpened(FilterEntry.Years)
        listOf("1990", "19991990", "18001990", "1990210").forEach {
            vm.onEntryChanged(it)
            vm.onEntryAdded()
            assertEquals(FilterEntry.Years, vm.entry, it)
        }
        vm.onEntryChanged("1990 1999")
        vm.onEntryAdded()
        assertEquals(1990..1999, vm.filters.years)

        vm.onEntryOpened(FilterEntry.Years)
        vm.onEntryChanged("2000")
        vm.onEntryClosed()
        assertEquals(1990..1999, vm.filters.years)
        assertEquals("", vm.entryText)
    }

    @Test
    fun WithAFilterOn_TypingLooksUpNothing_UntilItIsOff() = runTest(main) {
        val test = TestLibrary(this).also(libraries::add)
        test.routes.on("search/local") { json(fixtureList("TitleCard")) }
        val vm = viewModels.add(SearchViewModel(test.library))
        vm.onFiltersChanged(SearchFilters(years = 1990..1999))

        vm.onQueryChanged("heat")
        assertEquals(SearchResults.Idle, vm.results.value)
        vm.onFiltersChanged(SearchFilters())

        vm.results.first { it is SearchResults.Hits }
        assertEquals(1, test.routes.count("search/local"))
    }

    // The library credits Michael Mann as a director, and TMDB knows two more people of that name.
    private fun TestScope.directors(): TestLibrary {
        val test = TestLibrary(this).also(libraries::add)
        val heat = previewCard(7, "Heat", 1995)
            .copy(facts = TitleFacts(emptyList(), listOf(PersonRef(9, "Aimee Mann")), listOf(PersonRef(638, "Michael Mann"))))
        test.routes.on("titles") { json(listOf(heat)) }.on("titles") { json("[]") }.on("search") {
            json(
                ServerSearchResults(
                    library = emptyList(),
                    online = emptyList(),
                    state = OnlineState.Ok,
                    people = listOf(
                        PersonCandidate(638, "Michael Mann", "Directing", "/mann.jpg"),
                        PersonCandidate(2, "Delbert Mann", "Directing"),
                        PersonCandidate(9, "Aimee Mann", "Acting"),
                    ),
                ),
            )
        }
        return test
    }
}
