using System.Net;
using System.Reflection;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Wikidata;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

// Fixtures/wikidata holds the items of Heat (Q42198) and Breaking Bad (Q1079) and the names they point to, cut down from
// live answers of 2026-12-23.
public sealed class WikidataClientTests
{
    private const int Heat = -113277, BreakingBad = -903747;
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly FakeClock _clock = new();
    private readonly List<Uri> _asked = [];
    private readonly List<string> _agents = [];
    private string _found = Hits("Q42198");
    private string _summary = """{"type":"standard","extract":"Heat is a 1995 American crime film.","wikibase_item":"Q42198","content_urls":{"desktop":{"page":"https://en.wikipedia.org/wiki/Heat_(1995_film)"}}}""";
    private bool _on = true;

    [Fact]
    public async Task Off_NothingIsSent()
    {
        _on = false;

        var failure = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Client().SearchAnyAsync("Heat", Ct));

        Assert.Equal(UnavailableReason.NoKey, failure.Reason);
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task EveryRequest_NamesTheApp()
    {
        await Client().GetTitleAsync(Heat, TitleKind.Movie, Ct);

        Assert.Equal(4, _asked.Count); // the search, the item, the names and the article
        var version = typeof(WikidataClient).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
        Assert.All(_agents, agent => Assert.Equal($"ReelCabin/{version} (https://github.com/feluminais/ReelCabin)", agent));
    }

    [Fact]
    public async Task ASearch_GivesTitlesByTheirImdbNumber()
    {
        var found = Assert.Single(await Client().SearchAsync("Heat", 1995, TitleKind.Movie, Ct));

        Assert.Equal((Heat, TitleKind.Movie, "Heat", 1995), (found.TmdbId, found.Kind, found.Name, found.Year));
        Assert.Equal(3, found.Popularity);
        Assert.Contains("inlabel:\"Heat\" 1995 ", Question(_asked[0]));
    }

    [Fact]
    public async Task ASearchForMovies_LeavesShowsOut()
    {
        _found = Hits("Q42198", "Q1079");

        Assert.Equal([Heat], (await Client().SearchAsync("Heat", null, TitleKind.Movie, Ct)).Select(c => c.TmdbId));
        Assert.Equal([Heat, BreakingBad], (await Client().SearchAnyAsync("Heat", Ct)).Select(c => c.TmdbId));
    }

    [Fact]
    public async Task AYearNothingFoundHas_IsAskedWithoutToo()
    {
        await Client().SearchAsync("Heat", 1986, TitleKind.Movie, Ct);

        var questions = _asked.Select(Question).Where(q => q.Contains("inlabel", StringComparison.Ordinal)).ToList();
        Assert.Equal(2, questions.Count);
        Assert.DoesNotContain("1986", questions[1]);
    }

    [Theory]
    [InlineData("Mission: \"Impossible\" haswbstatement:P31", "Mission Impossible haswbstatement P31")]
    [InlineData("Ocean's 11*", "Ocean's 11")]
    public async Task WhatIsTyped_NeverChangesTheQuestion(string typed, string words)
    {
        await Client().SearchAnyAsync(typed, Ct);

        Assert.StartsWith($"inlabel:\"{words}\" ", Question(_asked[0]));
    }

    [Fact]
    public async Task NothingToSearchFor_IsNotAsked()
    {
        Assert.Empty(await Client().SearchAnyAsync("\"*", Ct));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task AMovie_HasItsFactsAndTheArticlesFirstParagraph()
    {
        var title = await Client().GetTitleAsync(Heat, TitleKind.Movie, Ct);

        Assert.Equal((Heat, "Heat", 1995, "tt0113277"), (title.TmdbId, title.Name, title.Year, title.ImdbId));
        Assert.Equal(TitleSource.Wikidata, title.From);
        Assert.Equal("Heat is a 1995 American crime film.", title.Overview);
        Assert.Equal("https://en.wikipedia.org/wiki/Heat_(1995_film)", title.OverviewUrl);
        Assert.Null(title.PosterPath);

        var facts = title.Facts!;
        Assert.Equal(170, facts.RuntimeMin);
        Assert.Equal(["Crime", "Drama", "Action", "Thriller"], facts.Genres); // from "crime drama film", "action film"…
        Assert.Equal(["Robert De Niro", "Al Pacino"], facts.Cast.Select(p => p.Name));
        Assert.Equal(["Michael Mann"], facts.Directors.Select(p => p.Name));
        Assert.Equal(["Michael Mann"], facts.Writers!.Select(p => p.Name));
        Assert.Equal(["Michael Mann"], facts.Producers!.Select(p => p.Name));
        Assert.Equal(["US"], facts.Countries!);
        Assert.Equal("en", facts.Language);
        Assert.Equal(["Regency Enterprises"], facts.Studios!.Select(s => s.Name));
        Assert.Equal(["Neil McCauley", "Vincent Hanna"], title.Cast!.Select(c => c.Role)); // one written out, one an item
    }

    [Fact]
    public async Task TheReleaseDate_IsTheAmericanOne() =>
        // Wikidata also has the year alone, a German date and a British one.
        Assert.Equal(new DateOnly(1995, 12, 15), (await Client().GetTitleAsync(Heat, TitleKind.Movie, Ct)).Extras!.Released);

    [Fact]
    public async Task AShow_ListsNoSeasons()
    {
        _found = Hits("Q1079");

        var show = await Client().GetTitleAsync(BreakingBad, TitleKind.Show, Ct);

        Assert.Equal((2008, 2013), (show.Year, show.EndYear));
        Assert.False(show.Ongoing);
        Assert.Empty(show.SeasonNumbers);
        Assert.Equal(62, show.Facts!.EpisodeCount);
        Assert.Equal(["Vince Gilligan"], show.Facts.Directors.Select(p => p.Name));
        Assert.Equal(["Vince Gilligan"], show.Facts.Producers!.Select(p => p.Name));
        Assert.Equal(["AMC"], show.Facts.Studios!.Select(s => s.Name));
        Assert.Equal("en", show.Facts.Language); // "American English"
        Assert.True((await Client().GetSeasonAsync(BreakingBad, 1, Ct)).IsUnlisted);
    }

    [Fact]
    public async Task AnArticleAboutSomethingElse_IsNoDescription()
    {
        _summary = _summary.Replace("Q42198", "Q5", StringComparison.Ordinal);

        var title = await Client().GetTitleAsync(Heat, TitleKind.Movie, Ct);

        Assert.Null(title.Overview);
        Assert.Null(title.OverviewUrl);
    }

    [Fact]
    public async Task ATitleWikidataDoesNotHave_IsNotFound()
    {
        _found = Hits();

        var failure = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Client().GetTitleAsync(Heat, TitleKind.Movie, Ct));

        Assert.Equal(UnavailableReason.NotFound, failure.Reason);
    }

    [Theory]
    [InlineData("badvalue", UnavailableReason.Refused)]
    [InlineData("internal_api_error_DBQueryError", UnavailableReason.ServerError)]
    public async Task AnErrorInAGoodAnswer_IsAFailure(string code, UnavailableReason reason)
    {
        _found = $$$"""{"error":{"code":"{{{code}}}","info":"Unrecognized value"}}""";

        var failure = await Assert.ThrowsAsync<MetadataUnavailableException>(() => Client().SearchAnyAsync("Heat", Ct));

        Assert.Equal((reason, (ApiService?)ApiService.Wikimedia), (failure.Reason, failure.Service));
    }

    // Wikimedia: without a Retry-After, wait at least five seconds.
    [Theory]
    [InlineData("ratelimited")]
    [InlineData("maxlag")]
    public async Task AskedToSlowDown_NothingIsSentForAWhile(string code)
    {
        var good = _found;
        _found = $$$"""{"error":{"code":"{{{code}}}","info":"Slow down"}}""";
        var client = Client();

        var failure = await Assert.ThrowsAsync<MetadataUnavailableException>(() => client.SearchAnyAsync("Heat", Ct));
        await Assert.ThrowsAsync<MetadataUnavailableException>(() => client.SearchAnyAsync("Heat", Ct));

        Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Wikimedia, _clock.GetUtcNow().AddSeconds(5)), failure.Problem);
        Assert.Single(_asked);

        _found = good;
        _clock.Advance(TimeSpan.FromSeconds(5));
        Assert.NotEmpty(await client.SearchAnyAsync("Heat", Ct));
    }

    [Fact]
    public async Task NamesAlreadyKnown_AreNotAskedForAgain()
    {
        var client = Client();
        await client.GetTitleAsync(Heat, TitleKind.Movie, Ct);
        var before = _asked.Count;

        await client.GetTitleAsync(Heat, TitleKind.Movie, Ct);

        Assert.Equal(before + 2, _asked.Count); // the item and the article
    }

    [Theory]
    [InlineData("epic film")]
    [InlineData("heist film")]
    public void AGenreWithoutACommonName_IsLeftOut(string name) => Assert.Empty(WikidataNames.Genres([name]));

    [Fact]
    public void AGenreOfTwoWords_IsOne() => Assert.Equal(["Science Fiction", "Comedy"], WikidataNames.Genres(["science fiction comedy film"]));

    private WikidataClient Client() => new(new HttpClient(new StubHandler((_, request) =>
    {
        _asked.Add(request.RequestUri!);
        _agents.Add(request.Headers.UserAgent.ToString());
        var url = request.RequestUri!.AbsoluteUri;
        return Json(url.Contains("/page/summary/", StringComparison.Ordinal) ? _summary
            : url.Contains("list=search", StringComparison.Ordinal) ? _found
            : url.Contains("claims", StringComparison.Ordinal) ? Fixture("items.json") : Fixture("names.json"));
    })), () => _on, new ActivityHub(), timeProvider: _clock);

    private static string Question(Uri asked)
    {
        var query = asked.Query.TrimStart('?').Split('&').FirstOrDefault(p => p.StartsWith("srsearch=", StringComparison.Ordinal));
        return query is null ? "" : Uri.UnescapeDataString(query["srsearch=".Length..]);
    }

    private static string Hits(params string[] ids) =>
        "{\"query\":{\"search\":[" + string.Join(',', ids.Select(id => $"{{\"ns\":0,\"title\":\"{id}\"}}")) + "]}}";

    private static string Fixture(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "wikidata", name));

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
