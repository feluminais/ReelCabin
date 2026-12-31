using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Desktop.ViewModels;

namespace ReelCabin.Desktop.Tests;

public sealed class FactRowsTests
{
    private const TitleFields Every = (TitleFields)(-1);

    private readonly List<BrowseTarget> _browsed = [];
    private readonly List<(string Site, string Url)> _sites = [];

    private IReadOnlyList<FactRow> Rows(TitleDetails title, TitleFields shown = Every) =>
        new FactRows(_browsed.Add, (site, url) => _sites.Add((site, url))).Of(new FactSource(title.Kind, title.TmdbId, title.Facts, title), shown);

    private static IEnumerable<string> Lines(IReadOnlyList<FactRow> rows) => rows.Select(r => $"{r.Label}: {string.Join(", ", r.Values.Select(v => v.Name))}");

    private static readonly TitleDetails Movie = new(155, TitleKind.Movie, "The Dark Knight", 2008, null, "x", 8.5, null, 152, [],
        ImdbId: "tt0468569",
        Facts: new TitleFacts(["Action"], [], [new PersonRef(525, "Christopher Nolan")], "en", 152)
        {
            Writers = [new PersonRef(525, "Christopher Nolan"), new PersonRef(527, "Jonathan Nolan")],
            Producers = [new PersonRef(556, "Emma Thomas")],
            AgeRating = "PG-13", Countries = ["GB", "US"], Studios = [new StudioRef("Legendary Pictures", 923)],
            Collection = "The Dark Knight Collection", Keywords = ["joker", "vigilante"],
        },
        From: TitleSource.Tmdb | TitleSource.Omdb)
    {
        Extras = new TitleExtras
        {
            Released = new DateOnly(2008, 7, 16), RottenTomatoes = 94, Metacritic = 85, Awards = "Won 2 Oscars", Budget = 185_000_000,
            BoxOffice = 1_004_558_444, TrailerUrl = "https://www.youtube.com/watch?v=kmJLuwP3MbY", Website = "https://example.com/",
        },
    };

    private static readonly TitleDetails Show = new(1399, TitleKind.Show, "Game of Thrones", 2011, 2019, "x", 8.4, null, null, [0, 1, 2, 3],
        Facts: new TitleFacts(["Drama"], [], [new PersonRef(9813, "David Benioff"), new PersonRef(228068, "D. B. Weiss")], "en", 57, 73)
        {
            Studios = [new StudioRef("HBO", 49)], Status = "Returning Series",
        },
        From: TitleSource.Tmdb)
    {
        Extras = new TitleExtras { Released = new DateOnly(2011, 4, 17), ShowType = "Miniseries" },
    };

    [Fact]
    public void AMovie_HasARowForEachField() => Assert.Equal(
        [
            "Age rating: PG-13", "Director: Christopher Nolan", "Writers: Christopher Nolan, Jonathan Nolan",
            "Producer: Emma Thomas", "Countries: United Kingdom, United States", "Language: English", "Released: 16 Jul 2008", "Studio: Legendary Pictures",
            "Movie series: The Dark Knight Collection", "Keywords: joker, vigilante", "Rotten Tomatoes: 94%", "Metacritic: 85/100",
            "Awards: Won 2 Oscars", "Budget: $185 million", "Box office: $1 billion", "Trailer: YouTube", "Links: IMDb, TMDB, Official site",
        ],
        Lines(Rows(Movie)));

    [Fact]
    public void AShow_HasItsOwnWords() => Assert.Equal(
        [
            "Creators: David Benioff, D. B. Weiss", "Language: English", "First aired: 17 Apr 2011", "Status: Returning series",
            "Type: Miniseries", "Episodes: 73 episodes in 3 seasons", "Network: HBO", "Links: TMDB",
        ],
        Lines(Rows(Show)));

    [Fact]
    public void AFieldThatIsOff_OrHasNoValue_HasNoRow()
    {
        Assert.Equal(["Age rating: PG-13"], Lines(Rows(Movie, TitleFields.AgeRating | TitleFields.Status | TitleFields.Genres)));

        var bare = new TitleDetails(-1, TitleKind.Movie, "Bare", null, null, null, null, null, null, []) { Extras = new TitleExtras() };
        Assert.Equal(["Links: IMDb"], Lines(Rows(bare))); // its number is its IMDb id
        Assert.Empty(new FactRows(null, null).Of(new FactSource(TitleKind.Show, null, null), Every));
    }

    [Fact]
    public void BeforeTheDetailsArrive_TheRowsHoldWhatTheLibraryKnows() => Assert.Equal(
        ["Age rating: PG-13", "Director: Christopher Nolan"],
        Lines(new FactRows(null, null).Of(
            new FactSource(TitleKind.Movie, 155, Movie.Facts), TitleFields.AgeRating | TitleFields.Director | TitleFields.Awards)));

    [Fact]
    public void APerson_OpensTheirTitles_AndASite_ItsPage()
    {
        var rows = Rows(Movie, TitleFields.Director | TitleFields.Links | TitleFields.AgeRating);

        rows[1].Values[0].Open!.Execute(null);
        rows[2].Values[1].Open!.Execute(null);

        Assert.Equal(("Christopher Nolan", 525), (_browsed.Single().Name, _browsed.Single().PersonId));
        Assert.Equal([("TMDB", "https://www.themoviedb.org/movie/155")], _sites);
    }

    [Theory]
    [InlineData(TitleFields.AgeRating, "PG-13", "PG-13")]
    [InlineData(TitleFields.Countries, "United Kingdom", "United Kingdom")]
    [InlineData(TitleFields.Studios, "Legendary Pictures", "Legendary Pictures")]
    [InlineData(TitleFields.Writers, "Christopher Nolan", "Christopher Nolan")]
    [InlineData(TitleFields.Producers, "Emma Thomas", "Emma Thomas")]
    [InlineData(TitleFields.Collection, "The Dark Knight Collection", "The Dark Knight Collection")]
    [InlineData(TitleFields.Keywords, "joker", "joker")]
    public void ATag_OpensTheTitlesThatHaveIt(TitleFields field, string name, string value)
    {
        Rows(Movie, field)[0].Values[0].Open!.Execute(null);

        var target = _browsed.Single();
        Assert.Equal(name, target.Name);
        Assert.Equal([new TitleTag(field, value)], target.Filters.Single().Tags);
        Assert.True(target.Filters.Single().Matches(new FilterSubject("x", TitleKind.Movie, 2008, null, Movie.Facts)));
    }

    [Fact]
    public void AShowsStatus_AndALanguage_OpenTheirTitlesToo()
    {
        Rows(Show, TitleFields.Status)[0].Values[0].Open!.Execute(null);
        Rows(Show, TitleFields.Language)[0].Values[0].Open!.Execute(null);

        Assert.Equal(["Returning series", "English"], _browsed.Select(b => b.Name));
        Assert.All(_browsed, b => Assert.True(b.Filters.Single().Matches(new FilterSubject("x", TitleKind.Show, 2011, null, Show.Facts))));
    }

    [Theory]
    [InlineData(999, "$999")]
    [InlineData(67_436_818, "$67.4 million")]
    [InlineData(2_923_706_026, "$2.92 billion")]
    public void Money_IsReadable(long amount, string text) => Assert.Equal(
        [$"Budget: {text}"],
        Lines(Rows(Movie with { Extras = new TitleExtras { Budget = amount } }, TitleFields.BoxOffice)));
}
