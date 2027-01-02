using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Library;

public sealed class SimilarTitlesTests
{
    private const int Open = 1;

    private static TitleRow Row(int id, TitleFacts? facts, int? year = 2000, TitleKind kind = TitleKind.Movie) =>
        new(id, 100 + id, kind, $"Title {id}", year, null, null, null, null, null, facts);

    private static TitleFacts Facts(
        string[]? genres = null, string[]? cast = null, string[]? directors = null, string[]? keywords = null, string[]? studios = null,
        string? series = null) =>
        new(genres ?? [], People(cast), People(directors))
        {
            Keywords = keywords, Studios = studios?.Select(s => new StudioRef(s)).ToList(), Collection = series,
        };

    // Ids as they come from two sources: the same person has another one in each.
    private static int _nextPerson;

    private static List<PersonRef> People(string[]? names) => (names ?? []).Select(n => new PersonRef(++_nextPerson, n)).ToList();

    private static IReadOnlyList<int> SimilarTo(TitleFacts? open, params TitleRow[] others) => SimilarTitles.To(Row(Open, open), others, 20);

    public static TheoryData<string, TitleFacts, bool> Shared => new()
    {
        { "a director", Facts(directors: ["Michael Mann"]), true },
        { "one genre", Facts(genres: ["Crime"]), false },
        { "two genres", Facts(genres: ["Crime", "Drama"]), false },
        { "three genres", Facts(genres: ["Crime", "Drama", "Thriller"]), true },
        { "an actor", Facts(cast: ["Al Pacino"]), false },
        { "an actor and a genre", Facts(cast: ["Al Pacino"], genres: ["Crime"]), true },
        { "two actors", Facts(cast: ["Al Pacino", "Robert De Niro"]), true },
        { "two genres and a keyword", Facts(genres: ["Crime", "Drama"], keywords: ["heist"]), true },
        { "a genre, a keyword and a studio", Facts(genres: ["Crime"], keywords: ["heist"], studios: ["Warner Bros."]), false },
        { "nothing", Facts(genres: ["Comedy"], cast: ["Someone Else"]), false },
    };

    [Theory]
    [MemberData(nameof(Shared))]
    public void ATitle_IsSimilar_OnlyWithEnoughInCommon(string what, TitleFacts facts, bool similar)
    {
        var heat = Facts(
            genres: ["Crime", "Drama", "Thriller"], cast: ["Al Pacino", "Robert De Niro"], directors: ["Michael Mann"],
            keywords: ["heist", "bank"], studios: ["Warner Bros.", "Regency"]);

        Assert.True(similar == (SimilarTo(heat, Row(2, facts)).Count == 1), what);
    }

    [Fact]
    public void Names_MatchInAnyCase()
    {
        var open = Facts(genres: ["Crime", "Drama"], keywords: ["Bank Heist"]);

        Assert.Equal([2], SimilarTo(open, Row(2, Facts(genres: ["crime", "DRAMA"], keywords: ["bank heist"]))));
    }

    // A family film made for TV and an adult cartoon made for TV are not alike for it.
    [Theory]
    [InlineData("TV Movie", null)]
    [InlineData(null, "sequel")]
    [InlineData(null, "aftercreditsstinger")]
    [InlineData(null, "duringcreditsstinger")]
    public void LabelsOfTheRelease_DoNotCount(string? genre, string? keyword)
    {
        var facts = Facts(genres: genre is null ? ["Animation", "Comedy"] : ["Animation", "Comedy", genre], keywords: keyword is null ? null : [keyword]);

        Assert.Empty(SimilarTo(facts, Row(2, facts)));
    }

    [Fact]
    public void MostInCommon_GoesFirst_AcrossMoviesAndShows()
    {
        var open = Facts(genres: ["Crime", "Drama", "Thriller"], cast: ["Al Pacino"], directors: ["Michael Mann"]);

        Assert.Equal([4, 3, 2], SimilarTo(open,
            Row(2, Facts(genres: ["Crime", "Drama", "Thriller"])), // 30
            Row(3, Facts(genres: ["Crime"], directors: ["Michael Mann"]), kind: TitleKind.Show), // 60
            Row(4, Facts(genres: ["Crime"], cast: ["Al Pacino"], directors: ["Michael Mann"])))); // 75
    }

    [Fact]
    public void TheMovieSeries_GoesFirst_InOrderOfRelease_HoweverLittleElseIsShared()
    {
        var open = Facts(genres: ["Crime"], directors: ["Francis Ford Coppola"], series: "The Godfather Collection");

        Assert.Equal([5, 3, 2], SimilarTo(open,
            Row(2, Facts(genres: ["Crime"], directors: ["Francis Ford Coppola"])),
            Row(3, Facts(series: "the godfather collection"), year: 1990),
            Row(4, Facts(series: "Another Collection")),
            Row(5, Facts(series: "The Godfather Collection"), year: 1974)));
    }

    [Fact]
    public void Equals_GoByTheNearestYear_ThenById_InAnyOrderTheyCome()
    {
        var facts = Facts(directors: ["Michael Mann"]);
        TitleRow[] others = [Row(6, facts, year: null), Row(5, facts, year: 1990), Row(3, facts, year: 2002), Row(4, facts, year: 1998), Row(2, facts, year: 2009)];

        Assert.Equal([3, 4, 2, 5, 6], SimilarTo(facts, others));
        Assert.Equal([3, 4, 2, 5, 6], SimilarTo(facts, [.. others.Reverse()]));
    }

    [Fact]
    public void NeverItself_AndNoMoreThanAskedFor()
    {
        var facts = Facts(directors: ["Michael Mann"]);
        var all = Enumerable.Range(Open, 30).Select(id => Row(id, facts)).ToList();

        Assert.Equal(Enumerable.Range(Open + 1, 5), SimilarTitles.To(all[0], all, 5));
    }

    [Fact]
    public void WithoutFacts_NothingIsSimilar()
    {
        var facts = Facts(directors: ["Michael Mann"]);

        Assert.Empty(SimilarTo(null, Row(2, facts)));
        Assert.Empty(SimilarTo(facts, Row(2, null)));
        Assert.Empty(SimilarTo(Facts(series: ""), Row(2, Facts(series: ""))));
    }
}
