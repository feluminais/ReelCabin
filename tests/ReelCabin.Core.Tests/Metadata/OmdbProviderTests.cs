using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Omdb;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

// OMDb as the title source, when there is no TMDB key. The bodies follow OMDb's documented shapes for ?s=, ?i= and
// &Season=; every value arrives as text, "N/A" when OMDb has none.
public sealed class OmdbProviderTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly List<Uri> _asked = [];

    private OmdbClient Client(string body) => new(new HttpClient(new StubHandler((_, request) =>
    {
        _asked.Add(request.RequestUri!);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    })), () => "key", new ActivityHub());

    private string Query => Uri.UnescapeDataString(Assert.Single(_asked).Query);

    [Fact]
    public async Task Search_AsksForTheKindAndYear_AndKeysResultsByTheirImdbNumber()
    {
        var client = Client(
            """
            {"Search":[
              {"Title":"Breaking Bad","Year":"2008–2013","imdbID":"tt0903747","Type":"series","Poster":"https://m.media-amazon.com/images/M/MV5BYmQ4YWMx@._V1_SX300.jpg"},
              {"Title":"Breaking Bad: Original Minisodes","Year":"2009–2011","imdbID":"tt1608371","Type":"series","Poster":"N/A"},
              {"Title":"A game","Year":"2010","imdbID":"tt9999999","Type":"game","Poster":"N/A"}
            ],"totalResults":"3","Response":"True"}
            """);

        var found = await client.SearchAsync("Breaking Bad", 2008, TitleKind.Show, Ct);

        Assert.Contains("s=Breaking Bad", Query, StringComparison.Ordinal);
        Assert.Contains("type=series", Query, StringComparison.Ordinal);
        Assert.Contains("y=2008", Query, StringComparison.Ordinal);
        Assert.Equal([-903747, -1608371], found.Select(c => c.TmdbId));
        Assert.All(found, c => Assert.Equal(TitleKind.Show, c.Kind));
        Assert.Equal(2008, found[0].Year);
        Assert.Equal("/omdb1MV5BYmQ4YWMx.jpg", found[0].PosterPath);
        Assert.Null(found[1].PosterPath);
        Assert.True(found[0].Popularity > found[1].Popularity); // OMDb's order stands in for popularity
    }

    [Fact]
    public async Task Search_ThatFindsNothing_IsEmpty()
    {
        var client = Client("""{"Response":"False","Error":"Movie not found!"}""");

        Assert.Empty(await client.SearchAsync("Nothing at all", null, TitleKind.Movie, Ct));
    }

    [Fact]
    public async Task Search_ForAShortTitleOmdbRefusesToSearch_AsksForTheTitleOfThatName()
    {
        var client = new OmdbClient(new HttpClient(new StubHandler((_, request) =>
        {
            _asked.Add(request.RequestUri!);
            var body = request.RequestUri!.Query.Contains("&t=Up", StringComparison.Ordinal)
                ? """{"Title":"Up","Year":"2009","imdbID":"tt1049413","Type":"movie","Poster":"N/A","Response":"True"}"""
                : """{"Response":"False","Error":"Too many results."}""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        })), () => "key", new ActivityHub());

        var found = Assert.Single(await client.SearchAsync("Up", 2009, TitleKind.Movie, Ct));

        Assert.Equal((-1049413, "Up", 2009), (found.TmdbId, found.Name, found.Year));
        Assert.Contains("y=2009", _asked[^1].Query, StringComparison.Ordinal);
        Assert.Equal(-1049413, Assert.Single(await client.SearchAnyAsync("Up", Ct)).TmdbId);
    }

    [Fact]
    public async Task Title_OfAShowStillRunning_IsOngoing_WithItsSeasonsRatingAndPeople()
    {
        var client = Client(
            """
            {"Title":"Severance","Year":"2022–","Runtime":"55 min","Genre":"Drama, Mystery, Sci-Fi","Director":"N/A",
             "Writer":"Dan Erickson (creator)","Actors":"Adam Scott, Britt Lower","Plot":"Office workers split their memories.",
             "Language":"English","Poster":"https://m.media-amazon.com/images/M/MV5BZDI5YzJh@@._V1_SX300.jpg",
             "imdbRating":"8.7","imdbVotes":"301,234","imdbID":"tt11280740","Type":"series","totalSeasons":"2","Response":"True"}
            """);

        var title = await client.GetTitleAsync(-11280740, TitleKind.Show, Ct);

        Assert.Contains("i=tt11280740", Query, StringComparison.Ordinal);
        Assert.Equal("Severance", title.Name);
        Assert.Equal(2022, title.Year);
        Assert.Null(title.EndYear);
        Assert.True(title.Ongoing);
        Assert.Equal([1, 2], title.SeasonNumbers);
        Assert.Equal(55, title.RuntimeMin);
        Assert.Null(title.Rating); // no TMDB rating
        Assert.Equal(8.7, title.ImdbRating);
        Assert.Equal(301234, title.ImdbVotes);
        Assert.Equal("tt11280740", title.ImdbId);
        Assert.Equal("/omdb2MV5BZDI5YzJh.jpg", title.PosterPath);
        Assert.Equal(["Drama", "Mystery", "Sci-Fi"], title.Facts!.Genres);
        Assert.Equal(["Adam Scott", "Britt Lower"], title.Facts.Cast.Select(p => p.Name));
        Assert.Equal(["Dan Erickson"], title.Facts.Directors.Select(p => p.Name));
        Assert.All(title.Facts.Cast, p => Assert.True(p.Id < 0));
        Assert.Equal(title.Facts.Cast.Select(p => new CastMember(p.Id, p.Name)), title.Cast);
        Assert.Equal("en", title.Facts.Language);
    }

    [Fact]
    public async Task Title_OfAFinishedShow_EndsInItsLastYear()
    {
        var client = Client("""{"Title":"Breaking Bad","Year":"2008–2013","Type":"series","totalSeasons":"5","imdbID":"tt0903747","Response":"True"}""");

        var title = await client.GetTitleAsync(-903747, TitleKind.Show, Ct);

        Assert.False(title.Ongoing);
        Assert.Equal(2008, title.Year);
        Assert.Equal(2013, title.EndYear);
    }

    [Fact]
    public async Task Title_WithATmdbId_IsNotAskedOfOmdb()
    {
        var client = Client("{}");

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => client.GetTitleAsync(1399, TitleKind.Show, Ct));
        Assert.Empty(_asked);
    }

    // As one of the title sources, OMDb is asked by the IMDb id of a title the app keys by its TMDB id.
    [Fact]
    public async Task ATitle_IsAskedByTheImdbId_WhateverItsKey()
    {
        ITitleSource source = Client("""{"Title":"Heat","Year":"1995","imdbID":"tt0113277","Type":"movie","Response":"True"}""");

        var title = await source.GetTitleAsync(new TitleIds(949, TitleKind.Movie, "tt0113277", 949), Ct);

        Assert.Contains("i=tt0113277", Query, StringComparison.Ordinal);
        Assert.Equal(-113277, title.TmdbId);
        Assert.Equal(TitleSource.Omdb, title.From);
    }

    [Fact]
    public void Knows_NeedsAWellFormedImdbId()
    {
        ITitleSource source = Client("{}");

        Assert.Equal(TitleSource.Omdb, source.Id);
        Assert.True(source.IsOn);
        Assert.True(source.Knows(new TitleIds(949, TitleKind.Movie, "tt0113277", 949)));
        Assert.False(source.Knows(TitleIds.Of(949, TitleKind.Movie)));
        Assert.False(source.Knows(new TitleIds(949, TitleKind.Movie, "tt12", 949)));
    }

    [Fact]
    public async Task Season_ListsEpisodesWithDatesRatingsAndTheirOwnIds()
    {
        var client = Client(
            """
            {"Title":"Severance","Season":"1","totalSeasons":"2","Episodes":[
              {"Title":"Good News About Hell","Released":"2022-02-18","Episode":"1","imdbRating":"8.0","imdbID":"tt11650328"},
              {"Title":"Half Loop","Released":"N/A","Episode":"2","imdbRating":"N/A","imdbID":"tt14143414"}
            ],"Response":"True"}
            """);

        var season = await client.GetSeasonAsync(-11280740, 1, Ct);

        Assert.Contains("Season=1", Query, StringComparison.Ordinal);
        Assert.Equal(1, season.Season);
        Assert.Equal(["Good News About Hell", "Half Loop"], season.Episodes.Select(e => e.Name));
        Assert.Equal(new DateOnly(2022, 2, 18), season.Episodes[0].AirDate);
        Assert.Null(season.Episodes[1].AirDate);
        Assert.Equal(8.0, season.Episodes[0].ImdbRating);
        Assert.Null(season.Episodes[1].ImdbRating);
        Assert.Null(season.Episodes[0].Rating);
        Assert.Equal("tt11650328", season.Episodes[0].ImdbId);
    }

    [Fact]
    public async Task SeasonZero_IsNotAskedFor()
    {
        var client = Client("{}");

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => client.GetSeasonAsync(-11280740, 0, Ct));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task EpisodeOverview_IsThePlot()
    {
        var client = Client("""{"Title":"Good News About Hell","Plot":"Mark is promoted.","Type":"episode","Response":"True"}""");

        Assert.Equal("Mark is promoted.", await client.GetEpisodeOverviewAsync("tt11650328", Ct));
    }

    [Fact]
    public async Task FindByImdbId_GivesTheOmdbIdAndKind()
    {
        var client = Client("""{"Title":"Heat","imdbID":"tt0113277","Type":"movie","Response":"True"}""");

        Assert.Equal((-113277, TitleKind.Movie), await client.FindByImdbIdAsync("tt0113277", Ct));
    }
}

public sealed class ImdbKeysTests
{
    [Theory]
    [InlineData("tt0944947", -944947)]
    [InlineData("tt11280740", -11280740)]
    public void AnImdbId_RoundTrips(string imdbId, int id)
    {
        Assert.Equal(id, ImdbKeys.FromImdb(imdbId));
        Assert.Equal(imdbId, ImdbKeys.ToImdb(id));
        Assert.True(ImdbKeys.IsImdbKey(id));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("nm0000158")]
    [InlineData("tt12")]
    [InlineData("ttabcdefg")]
    public void AnythingElse_IsNoId(string? text) => Assert.Null(ImdbKeys.FromImdb(text));

    [Fact]
    public void ATmdbId_IsNoOmdbId()
    {
        Assert.False(ImdbKeys.IsImdbKey(1399));
        Assert.Throws<ArgumentOutOfRangeException>(() => ImdbKeys.ToImdb(1399));
    }
}

public sealed class OmdbPostersTests
{
    [Theory]
    [InlineData("https://m.media-amazon.com/images/M/MV5BYmQ4YWMx@._V1_SX300.jpg", "/omdb1MV5BYmQ4YWMx.jpg")]
    [InlineData("https://m.media-amazon.com/images/M/MV5BZDI5YzJh@@._V1_SX300.jpg", "/omdb2MV5BZDI5YzJh.jpg")]
    public void APosterLink_BecomesAPathAndBackAtTheAskedWidth(string url, string path)
    {
        Assert.Equal(path, OmdbPosters.FromUrl(url));
        Assert.True(TmdbImageName.IsValid(path[1..]));
        Assert.Equal(url.Replace("SX300", "SX780", StringComparison.Ordinal), OmdbPosters.UrlOf(path[1..], 780)!.ToString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("N/A")]
    [InlineData("https://example.com/images/M/MV5B@._V1_SX300.jpg")]
    [InlineData("https://m.media-amazon.com/images/M/no-sign.jpg")]
    public void AnythingElse_IsNoPoster(string? url) => Assert.Null(OmdbPosters.FromUrl(url));

    [Fact]
    public void ATmdbFileName_IsNoOmdbPoster() => Assert.Null(OmdbPosters.UrlOf("abc123.jpg", 342));
}
