using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Library;

public sealed class TitleFilterTests
{
    private static readonly FilterSubject Heat = new("Héat: Redux", TitleKind.Movie, 1995, 8.2,
        new TitleFacts(["Crime", "Drama"], [new PersonRef(1, "Al Pacino")], [new PersonRef(2, "Michael Mann")], "en", 170));

    private static readonly FilterSubject Unknown = new("Home video", TitleKind.Movie, null, null, null);

    public static TheoryData<TitleFilter, bool> Cases => new()
    {
        { new TitleFilter(), true },
        { new TitleFilter(Text: "heat red"), true },
        { new TitleFilter(Text: "cold"), false },
        { new TitleFilter(Kind: TitleKind.Show), false },
        { new TitleFilter(Genre: "crime"), true },
        { new TitleFilter(Genre: "Comedy"), false },
        { new TitleFilter(Actor: "al pacino"), true },
        { new TitleFilter(Actor: "Michael Mann"), false },
        { new TitleFilter(Director: "Michael Mann"), true },
        { new TitleFilter(Decade: 1990), true },
        { new TitleFilter(YearFrom: 1990, YearTo: 1999), true },
        { new TitleFilter(YearFrom: 1996), false },
        { new TitleFilter(YearTo: 1994), false },
        { new TitleFilter(Decade: 2000), false },
        { new TitleFilter(MinRating: 8), true },
        { new TitleFilter(MinRating: 9), false },
        { new TitleFilter(Runtime: RuntimeBand.Over120), true },
        { new TitleFilter(Runtime: RuntimeBand.UpTo120), false },
        { new TitleFilter(Language: "en"), true },
        { new TitleFilter(Language: "fr"), false },
        { new TitleFilter(Genre: "Crime", Decade: 2000), false },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void Matches_EveryFieldThatIsSet(TitleFilter filter, bool expected) => Assert.Equal(expected, filter.Matches(Heat));

    private static readonly FilterSubject Tagged = Heat with
    {
        Facts = Heat.Facts! with
        {
            Keywords = ["heist", "detective"], Studios = [new StudioRef("Regency", 508)], Countries = ["US"], AgeRating = "R",
            Collection = "Heat Collection", Writers = [new PersonRef(2, "Michael Mann")],
            Producers = [new PersonRef(3, "Art Linson")], Status = "Ended",
        },
    };

    [Theory]
    [InlineData(TitleFields.Keywords, "Heist", true)]
    [InlineData(TitleFields.Keywords, "Regency", false)]
    [InlineData(TitleFields.Studios, "Regency", true)]
    [InlineData(TitleFields.Countries, "United States", true)]
    [InlineData(TitleFields.AgeRating, "R", true)]
    [InlineData(TitleFields.AgeRating, "PG", false)]
    [InlineData(TitleFields.Collection, "Heat Collection", true)]
    [InlineData(TitleFields.Writers, "Michael Mann", true)]
    [InlineData(TitleFields.Producers, "Art Linson", true)]
    [InlineData(TitleFields.Status, "Ended", true)]
    public void ATag_MatchesTitlesThatHaveIt(TitleFields field, string value, bool expected)
    {
        var filter = new TitleFilter { Tags = [new TitleTag(field, value)] };

        Assert.Equal(expected, filter.Matches(Tagged));
        Assert.False(filter.Matches(Heat));
        Assert.False(filter.Matches(Unknown));
    }

    [Fact]
    public void EveryTagHasToMatch()
    {
        Assert.True(new TitleFilter { Tags = [new(TitleFields.Keywords, "heist"), new(TitleFields.AgeRating, "R")] }.Matches(Tagged));
        Assert.False(new TitleFilter { Tags = [new(TitleFields.Keywords, "heist"), new(TitleFields.AgeRating, "PG")] }.Matches(Tagged));
    }

    [Fact]
    public void And_JoinsTwoFilters_AndAskForBothGenres()
    {
        var both = new TitleFilter(Genre: "Drama", YearFrom: 1990, MinRating: 6).And(
            new TitleFilter(Genre: "Crime", YearFrom: 1995, YearTo: 1999, MinRating: 7) { Tags = [new(TitleFields.Keywords, "heist")] })!;

        Assert.Equal(("Drama", 1995, 1999, 7.0), (both.Genre, both.YearFrom, both.YearTo, both.MinRating));
        Assert.Equal([new TitleTag(TitleFields.Keywords, "heist"), new TitleTag(TitleFields.Genres, "Crime")], both.Tags);
        Assert.True(both.Matches(Tagged with { Facts = Tagged.Facts! with { Genres = ["Crime", "Drama"] } }));
        Assert.False(both.Matches(Tagged with { Facts = Tagged.Facts! with { Genres = ["Drama"] } }));
    }

    [Fact]
    public void And_IsNull_WhenTheTwoCannotBeOneFilter()
    {
        Assert.Null(new TitleFilter(Decade: 1990).And(new TitleFilter(Decade: 2000)));
        Assert.Null(new TitleFilter(Actor: "Ann").And(new TitleFilter(Actor: "Bo")));
        Assert.Equal("Ann", new TitleFilter(Actor: "Ann").And(new TitleFilter(Actor: "Ann"))?.Actor);
    }

    [Theory]
    [InlineData(1990, null, null, 1990, 1999)]
    [InlineData(1990, 1995, 2005, 1995, 1999)]
    [InlineData(null, 1995, null, 1995, null)]
    public void Years_JoinTheDecadeAndTheRange(int? decade, int? from, int? to, int? first, int? last) =>
        Assert.Equal((first, last), new TitleFilter(Decade: decade, YearFrom: from, YearTo: to).Years());

    [Fact]
    public void Years_AreNull_WhenNoneIsLeft() => Assert.Null(new TitleFilter(Decade: 1990, YearFrom: 2000).Years());

    [Fact]
    public void EveryTag_IsAFieldTheCatalogFiltersBy() => Assert.All(TitleTags.Fields, field =>
        Assert.True((FieldCatalog.Filters(TitleKind.Movie) | FieldCatalog.Filters(TitleKind.Show)).HasFlag(field), $"{field}"));

    [Theory]
    [InlineData("heis", FacetKind.Keyword, "heist")]
    [InlineData("regency", FacetKind.Studio, "Regency")]
    [InlineData("united st", FacetKind.Country, "United States")]
    [InlineData("heat coll", FacetKind.Collection, "Heat Collection")]
    public void Facets_FindTags_AndTheirFilterFindsTheTitles(string query, FacetKind kind, string value)
    {
        var facet = Assert.Single(Facets.Find(query, [Tagged, Heat], 5));

        Assert.Equal(new Facet(kind, value, 1), facet);
        Assert.True(facet.ToFilter().Matches(Tagged));
        Assert.False(facet.ToFilter().Matches(Heat));
    }

    [Fact]
    public void Facets_LimitEachKind_SoKeywordsLeaveThePeopleIn()
    {
        var facts = new TitleFacts([], [new PersonRef(1, "Manuel Mandy")], [])
        {
            Keywords = ["man", "man eater", "man hunt", "man vs machine"],
        };

        var found = Facets.Find("man", [Heat with { Facts = facts }], 2);

        Assert.Equal([FacetKind.Keyword, FacetKind.Keyword, FacetKind.Actor], found.Select(f => f.Kind));
    }

    [Fact]
    public void AnUnknownValue_DoesNotMatchAFilterOnIt()
    {
        Assert.False(new TitleFilter(MinRating: 1).Matches(Unknown));
        Assert.False(new TitleFilter(Decade: 0).Matches(Unknown));
        Assert.False(new TitleFilter(Genre: "Drama").Matches(Unknown));
        Assert.True(new TitleFilter(Text: "home").Matches(Unknown));
    }

    [Fact]
    public void OnlineCandidateFilterSubject_KeepsOnlyFieldsTheCandidateKnows()
    {
        var subject = FilterSubject.Of(new SearchCandidate(42, TitleKind.Movie, "Dune", null, 2010, 0, 8, null, null));

        Assert.True(new TitleFilter(Text: "dune", Kind: TitleKind.Movie, Decade: 2010, MinRating: 8).Matches(subject));
        Assert.False(new TitleFilter(Genre: "Drama").Matches(subject));
        Assert.False(new TitleFilter(Actor: "Zendaya").Matches(subject));
        Assert.False(new TitleFilter(Director: "Denis Villeneuve").Matches(subject));
        Assert.False(new TitleFilter(Runtime: RuntimeBand.UpTo120).Matches(subject));
        Assert.False(new TitleFilter(Language: "en").Matches(subject));
        Assert.False(new TitleFilter(DownloadedOnly: true).Matches(subject));
        Assert.False(new TitleFilter(Seen: WatchState.Unwatched).Matches(subject));
    }

    [Fact]
    public void Downloaded_LeavesOutTitlesNotOnThisPc()
    {
        Assert.False(new TitleFilter(DownloadedOnly: true).Matches(Heat with { Downloaded = false }));
    }

    [Theory]
    [InlineData(false, false, WatchState.Unwatched)]
    [InlineData(false, true, WatchState.Started)]
    [InlineData(true, false, WatchState.Watched)]
    public void Seen_MatchesOnlyTitlesInThatState(bool watched, bool started, WatchState state)
    {
        var subject = Heat with { Watched = watched, Started = started };

        foreach (var seen in Enum.GetValues<WatchState>())
            Assert.Equal(seen == state, new TitleFilter(Seen: seen).Matches(subject));
        Assert.True(new TitleFilter().Matches(subject));
    }

    [Fact]
    public void LanguageName_ReadsKnownCodes_AndKeepsOthers()
    {
        Assert.Equal("French", TitleFilter.LanguageName("fr"));
        Assert.Equal("qqq", TitleFilter.LanguageName("qqq"));
    }

    [Fact]
    public void Facets_FindGenresAndPeople_AndCountTheirTitles()
    {
        var other = Heat with { Name = "Collateral", Year = 2004 };

        Assert.Equal(new Facet(FacetKind.Genre, "Drama", 2), Assert.Single(Facets.Find("dram", [Heat, other], 5)));
        Assert.Equal(new Facet(FacetKind.Actor, "Al Pacino", 2, 1), Assert.Single(Facets.Find("pac", [Heat, other], 5)));
        Assert.Equal(new Facet(FacetKind.Director, "Michael Mann", 2, 2), Assert.Single(Facets.Find("mich man", [Heat, other], 5)));
        Assert.Empty(Facets.Find("a", [Heat], 5));
        Assert.Empty(Facets.Find("al", [Heat], 5)); // too short for a name
    }

    [Theory]
    [InlineData("1990s")]
    [InlineData("90s")]
    public void Facets_FindADecade(string query)
    {
        var facet = Assert.Single(Facets.Find(query, [Heat, Unknown], 5));

        Assert.Equal(new Facet(FacetKind.Decade, "1990s", 1), facet);
        Assert.Equal(new TitleFilter(Decade: 1990), facet.ToFilter());
    }

    [Fact]
    public void Facets_FindADecade_WhenTheCollectionIsEmpty()
    {
        var facet = Assert.Single(Facets.Find("1990s", [], 5));

        Assert.Equal(new Facet(FacetKind.Decade, "1990s", 0), facet);
    }

    [Fact]
    public void Facets_FindOnlineGenres_WithoutLocalCounts()
    {
        var facet = Assert.Single(Facets.FindOnlineGenres("crime", ["Drama", "Crime", "Crime"], 5));

        Assert.Equal(new Facet(FacetKind.Genre, "Crime", 0), facet);
    }

    [Fact]
    public void Facets_LeaveABareYearToTheTitleSearch() => Assert.Empty(Facets.Find("1990", [Heat], 5));

    [Fact]
    public async Task Search_ReturnsPeople_AndAPersonsCreditsOncePerTitle()
    {
        var client = new TmdbClient(
            new HttpClient(new StubHandler((_, request) => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(
                    request.RequestUri!.AbsolutePath.EndsWith("combined_credits", StringComparison.Ordinal)
                        ? """
                          {"cast":[{"id":1,"media_type":"movie","title":"Small","vote_count":2},
                                   {"id":2,"media_type":"tv","name":"Big","vote_count":50},
                                   {"id":2,"media_type":"tv","name":"Big","vote_count":50}],
                           "crew":[{"id":3,"media_type":"movie","title":"Directed","job":"Director"},
                                   {"id":4,"media_type":"movie","title":"Produced","job":"Producer"}]}
                          """
                        : """
                          {"results":[{"id":9,"media_type":"person","name":"Ann","known_for_department":"Acting"},
                                      {"id":1,"media_type":"movie","title":"Small"}]}
                          """,
                    Encoding.UTF8, "application/json"),
            })),
            () => "0123456789abcdef0123456789abcdef",
            new ActivityHub(new FakeClock()));

        var found = await client.SearchEverythingAsync("ann", CancellationToken.None);
        var credits = await client.GetPersonCreditsAsync(9, CancellationToken.None);

        Assert.Equal(new PersonCandidate(9, "Ann", "Acting"), Assert.Single(found.People));
        Assert.Equal("Small", Assert.Single(found.Titles).Name);
        Assert.Equal(["Big", "Small"], credits.Acting.Select(c => c.Name));
        Assert.Equal("Directed", Assert.Single(credits.Directing).Name);
    }

    // ---- Votes ----

    [Theory]
    [InlineData(100, null, RatingSource.Imdb, 150, 20, true)]
    [InlineData(100, null, RatingSource.Tmdb, 150, 20, false)]
    [InlineData(null, 100, RatingSource.Imdb, 150, 20, false)]
    [InlineData(100, 200, RatingSource.Imdb, 0, 150, true)] // no count from the source: the other one's
    [InlineData(100, 200, RatingSource.Tmdb, 150, 0, true)]
    [InlineData(null, 100, RatingSource.Imdb, 0, 0, false)] // no count at all
    public void Votes_AreTheSources_OrTheOthersWhereItHasNone(int? min, int? max, RatingSource source, int imdb, int tmdb, bool expected) =>
        Assert.Equal(expected, new TitleFilter { Votes = new VoteRange(min, max, source) }.Matches(Heat with { ImdbVotes = imdb, TmdbVotes = tmdb }));

    // ---- As it is stored ----

    [Fact]
    public void Json_KeepsEveryField_AndNamesTheEnums()
    {
        var filter = new TitleFilter(
            "heat", TitleKind.Show, "Crime", "Al Pacino", "Michael Mann", 1990, 7.5, RuntimeBand.Over120, "en", true, WatchState.Started, 1991, 1999)
        {
            Tags = [new TitleTag(TitleFields.Keywords, "heist")],
            Votes = new VoteRange(100, 200, RatingSource.Imdb),
        };

        var json = filter.ToJson();
        var read = TitleFilter.FromJson(json)!;

        Assert.Equal(json, read.ToJson());
        Assert.Equal(filter with { Tags = [] }, read with { Tags = [] });
        Assert.Equal(filter.Tags, read.Tags);
        foreach (var name in (string[])["\"Show\"", "\"Over120\"", "\"Started\"", "\"Keywords\"", "\"Imdb\""]) Assert.Contains(name, json, StringComparison.Ordinal);
    }

    [Fact]
    public void Json_LeavesOutWhatFiltersNothing()
    {
        Assert.Equal("""{"genre":"Crime"}""", new TitleFilter(Text: "  ", Genre: "Crime").ToJson());
        Assert.Equal("{}", new TitleFilter().ToJson());
        Assert.Empty(TitleFilter.FromJson("""{"genre":"Crime","tags":null}""")!.Tags);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("null")]
    [InlineData("not json")]
    [InlineData("""{"runtime":"UpTo45"}""")]
    [InlineData("""{"seen":7}""")]
    [InlineData("""{"tags":[{"field":"None","value":"heist"}]}""")]
    [InlineData("""{"tags":[{"field":"Keywords","value":null}]}""")]
    [InlineData("""{"tags":[null]}""")]
    public void Json_ThatCannotBeRead_IsNoFilter(string? json) => Assert.Null(TitleFilter.FromJson(json));

    [Fact]
    public void IsEmpty_WithNothingToMatch()
    {
        Assert.True(new TitleFilter().IsEmpty);
        Assert.True(new TitleFilter(Text: "  ").IsEmpty);
        TitleFilter[] filters =
        [
            new(Text: "a"), new(Kind: TitleKind.Movie), new(Genre: "a"), new(Actor: "a"), new(Director: "a"), new(Decade: 1990), new(MinRating: 1),
            new(Runtime: RuntimeBand.UpTo30), new(Language: "en"), new(DownloadedOnly: true), new(Seen: WatchState.Unwatched), new(YearFrom: 1),
            new(YearTo: 1), new() { Tags = [new TitleTag(TitleFields.Keywords, "a")] }, new() { Votes = new VoteRange(1, null, RatingSource.Tmdb) },
        ];
        Assert.DoesNotContain(filters, filter => filter.IsEmpty);
    }
}
