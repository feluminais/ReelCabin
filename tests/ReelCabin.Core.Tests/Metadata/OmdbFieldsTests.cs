using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Omdb;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>The fields OMDb sends with a title beside the ones it was read for from the start.</summary>
public sealed class OmdbFieldsTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private static Task<TitleDetails> Read(TitleKind kind, string json) => new OmdbClient(
        new HttpClient(new StubHandler((_, _) =>
            new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") })),
        () => "key", new ActivityHub()).GetTitleAsync(-1375666, kind, Ct);

    [Fact]
    public async Task AMovie_BringsItsScoresAwardsAndTags()
    {
        var movie = await Read(TitleKind.Movie, """
            {"Title":"Inception","Year":"2010","Rated":"PG-13","Released":"16 Jul 2010","Director":"Christopher Nolan",
             "Writer":"Christopher Nolan","Country":"United States, United Kingdom, Atlantis","Awards":"Won 4 Oscars. 159 wins & 220 nominations total",
             "Ratings":[{"Source":"Internet Movie Database","Value":"8.8/10"},{"Source":"Rotten Tomatoes","Value":"87%"},{"Source":"Metacritic","Value":"74/100"}],
             "BoxOffice":"$292,587,330","Production":"N/A","Website":"N/A","imdbID":"tt1375666","Type":"movie","Response":"True"}
            """);

        var facts = movie.Facts!;
        Assert.Equal(["Christopher Nolan"], facts.Writers!.Select(w => w.Name));
        Assert.Equal(["US", "GB"], facts.Countries);
        Assert.Equal("PG-13", facts.AgeRating);
        Assert.Null(facts.Studios);
        Assert.Equal(
            new TitleExtras
            {
                Released = new DateOnly(2010, 7, 16), RottenTomatoes = 87, Metacritic = 74, BoxOffice = 292_587_330,
                Awards = "Won 4 Oscars. 159 wins & 220 nominations total",
            },
            movie.Extras);
    }

    // OMDb has no creators of a show: its writers stand in for them, and are not named a second time.
    [Fact]
    public async Task AShowsWriters_AreItsCreatorsOnly()
    {
        var show = await Read(TitleKind.Show, """{"Title":"S","Year":"2022–","Writer":"Dan Erickson","Type":"series","imdbID":"tt1375666","Response":"True"}""");

        Assert.Equal("Dan Erickson", show.Facts!.Directors.Single().Name);
        Assert.Null(show.Facts.Writers);
    }

    [Fact]
    public async Task WhatOmdbHasNoValueFor_IsNoValue()
    {
        var movie = await Read(TitleKind.Movie, """
            {"Title":"M","Year":"2010","Rated":"Not Rated","Released":"N/A","Writer":"N/A","Country":"N/A","Awards":"N/A","Ratings":[],
             "Metascore":"N/A","BoxOffice":"N/A","Production":"N/A","Website":"N/A","imdbID":"tt1375666","Type":"movie","Response":"True"}
            """);

        Assert.Equal(new TitleExtras(), movie.Extras);
        Assert.Equal(new TitleFacts([], [], []), movie.Facts);
    }
}
