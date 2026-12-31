using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class TitleMergeTests
{
    private static readonly TitleFacts Full =
        new(["Crime"], [new PersonRef(1, "Al Pacino")], [new PersonRef(2, "Michael Mann")], "en", 170);

    private static readonly TitleDetails Omdb = new(-113277, TitleKind.Movie, "HEAT", 1996, null, "OMDb's plot.", null,
        "/omdb1poster.jpg", 171, [], ImdbId: "tt0113277", ImdbRating: 8.3, ImdbVotes: 700_000,
        Facts: new TitleFacts(["Drama"], [new PersonRef(-5, "Robert De Niro")], [], "de", 171), From: TitleSource.Omdb);

    private static TitleDetails Tmdb(string? overview = "A crew of thieves.", string? poster = "/a.jpg", TitleFacts? facts = null) =>
        new(949, TitleKind.Movie, "Heat", 1995, null, overview, 7.9, poster, 170, [], Facts: facts ?? Full, From: TitleSource.Tmdb);

    [Fact]
    public void ACompleteTitle_HasNoGaps() => Assert.False(TitleMerge.HasGaps(Tmdb(), TitleSource.Omdb));

    [Theory]
    [InlineData(null, "/a.jpg")]
    [InlineData("A crew of thieves.", null)]
    public void AMissingDescriptionOrPoster_IsAGap(string? overview, string? poster) =>
        Assert.True(TitleMerge.HasGaps(Tmdb(overview, poster), TitleSource.Omdb));

    [Fact]
    public void NoGenresOrNoCast_IsAGap_NoDirectorIsNot()
    {
        Assert.True(TitleMerge.HasGaps(Tmdb(facts: Full with { Genres = [] }), TitleSource.Omdb));
        Assert.True(TitleMerge.HasGaps(Tmdb(facts: Full with { Cast = [] }), TitleSource.Omdb));
        Assert.True(TitleMerge.HasGaps(Tmdb() with { Facts = null }, TitleSource.Omdb));
        Assert.False(TitleMerge.HasGaps(Tmdb(facts: Full with { Directors = [], RuntimeMin = null }), TitleSource.Omdb));
    }

    [Fact]
    public void Fill_TakesOnlyWhatIsMissing_AndKeepsTheTitlesOwnIdentity()
    {
        var filled = TitleMerge.Fill(Tmdb(overview: null, facts: Full with { Cast = [], Language = null }), Omdb);

        Assert.Equal("OMDb's plot.", filled.Overview);
        Assert.Equal("/a.jpg", filled.PosterPath);
        Assert.Equal(["Crime"], filled.Facts!.Genres);
        Assert.Equal("Robert De Niro", filled.Facts.Cast.Single().Name);
        Assert.Equal("Michael Mann", filled.Facts.Directors.Single().Name);
        Assert.Equal(("de", 170), (filled.Facts.Language, filled.Facts.RuntimeMin));
        Assert.Equal((949, "Heat", 1995, 7.9, 170), (filled.TmdbId, filled.Name, filled.Year, filled.Rating, filled.RuntimeMin));
        Assert.Equal(("tt0113277", 8.3, 700_000), (filled.ImdbId, filled.ImdbRating, filled.ImdbVotes));
        Assert.Equal(TitleSource.Tmdb | TitleSource.Omdb, filled.From);
    }

    [Fact]
    public void Fill_TakesTheFactsWhole_WhenTheTitleHasNone()
    {
        var filled = TitleMerge.Fill(Tmdb(poster: null) with { Facts = null, RuntimeMin = null }, Omdb);

        Assert.Equal(Omdb.Facts, filled.Facts);
        Assert.Equal(("/omdb1poster.jpg", 171), (filled.PosterPath, filled.RuntimeMin));
    }

    // The two numbers are one reading: a rating never arrives with another source's vote count.
    [Fact]
    public void Fill_KeepsAnImdbRatingTheTitleHas_WithItsOwnVotes()
    {
        var filled = TitleMerge.Fill(Tmdb(overview: null) with { ImdbRating = 8.1, ImdbVotes = 5 }, Omdb);

        Assert.Equal((8.1, 5), (filled.ImdbRating, filled.ImdbVotes));
    }

    [Fact]
    public void Fill_TakesMissingTmdbVotes_AndKeepsOwnTmdbVotes()
    {
        var filled = TitleMerge.Fill(Tmdb() with { TmdbVotes = 0 }, Tmdb() with { TmdbVotes = 2400 });
        Assert.Equal(2400, filled.TmdbVotes);

        var kept = TitleMerge.Fill(Tmdb() with { TmdbVotes = 510 }, Tmdb() with { TmdbVotes = 2400 });
        Assert.Equal(510, kept.TmdbVotes);
    }

    [Fact]
    public void Fill_TakesEachMissingTagAndExtra_AndKeepsTheTitlesOwn()
    {
        var own = Tmdb(facts: Full with { Countries = ["US"], AgeRating = "R", Producers = [] }) with
        {
            Extras = new TitleExtras { BoxOffice = 187_000_000, Tagline = "A Los Angeles crime saga" },
        };
        var other = Omdb with
        {
            Facts = Omdb.Facts! with { Countries = ["DE"], AgeRating = "PG", Writers = [new PersonRef(-3, "Michael Mann")], Producers = [new PersonRef(-4, "Art Linson")] },
            Extras = new TitleExtras { BoxOffice = 67_000_000, RottenTomatoes = 84, Awards = "15 nominations" },
        };

        var filled = TitleMerge.Fill(own, other);

        Assert.Equal(["US"], filled.Facts!.Countries);
        Assert.Equal(("R", "Michael Mann"), (filled.Facts.AgeRating, filled.Facts.Writers!.Single().Name));
        Assert.Equal("Art Linson", filled.Facts.Producers!.Single().Name);
        Assert.Empty(TitleMerge.Fill(own, Omdb).Facts!.Producers!); // still known to have been asked for
        Assert.Equal(
            new TitleExtras { BoxOffice = 187_000_000, Tagline = "A Los Angeles crime saga", RottenTomatoes = 84, Awards = "15 nominations" },
            filled.Extras);
    }

    [Fact]
    public void Facts_AreComparedByEveryTag()
    {
        TitleFacts Tagged(string keyword) => Full with { Keywords = [keyword], Writers = [new PersonRef(1, "A")], Studios = [new StudioRef("S", 1)], Countries = ["US"] };

        Assert.Equal(Tagged("heist"), Tagged("heist"));
        Assert.NotEqual(Tagged("heist"), Tagged("robbery"));
        Assert.NotEqual(Full, Full with { Status = "Ended" });
        Assert.NotEqual(Full, Full with { Keywords = ["heist"] });
        Assert.NotEqual(Full, Full with { Producers = [] });
    }
}
