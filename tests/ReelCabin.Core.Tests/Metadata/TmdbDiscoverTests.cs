using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>What TMDB's Discover is asked for each part of a filter.</summary>
public sealed class TmdbDiscoverTests
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly List<Uri> _asked = [];
    private readonly TmdbClient _client;

    public TmdbDiscoverTests() => _client = new TmdbClient(new HttpClient(new Held(new StubHandler((_, request) =>
    {
        _asked.Add(request.RequestUri!);
        if (_failing is { } page && request.RequestUri!.Query.Contains($"page={page}", StringComparison.Ordinal))
            return new HttpResponseMessage(HttpStatusCode.InternalServerError);
        return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Answer(request.RequestUri!), Encoding.UTF8, "application/json") };
    }), () => _answering)), () => "0123456789abcdef0123456789abcdef", new ActivityHub());

    private int? _failing;
    private Task _answering = Task.CompletedTask;

    private sealed class Held(HttpMessageHandler inner, Func<Task> until) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var answer = await base.SendAsync(request, cancellationToken);
            await until().WaitAsync(cancellationToken);
            return answer;
        }
    }

    private string Answer(Uri asked) => asked.AbsolutePath switch
    {
        "/3/genre/movie/list" => """{"genres":[{"id":80,"name":"Crime"},{"id":18,"name":"Drama"}]}""",
        "/3/genre/tv/list" => """{"genres":[{"id":80,"name":"Crime"},{"id":18,"name":"Drama"}]}""",
        "/3/search/keyword" => """{"results":[{"id":1,"name":"heist gone wrong"},{"id":10051,"name":"heist"}]}""",
        "/3/search/company" => """{"results":[{"id":923,"name":"Legendary Pictures"},{"id":9,"name":"Legendary Television"},{"id":77,"name":"Legendary Pictures"}]}""",
        "/3/person/7/combined_credits" => """
            {"cast":[{"id":10,"media_type":"movie","title":"Ten","genre_ids":[80],"original_language":"en"},
                     {"id":11,"media_type":"movie","title":"Eleven","genre_ids":[80],"original_language":"fr"},
                     {"id":20,"media_type":"tv","name":"Twenty","genre_ids":[80],"original_language":"en"}],"crew":[]}
            """,
        _ => _discovered,
    };

    private string _discovered = """{"results":[{"id":10,"title":"Ten","name":"Ten"}],"total_pages":1}""";

    private async Task<string> Asked(TitleKind kind, DiscoverQuery query)
    {
        _asked.Clear();
        await _client.DiscoverAsync(kind, query, Ct);
        return _asked.Count == 0 ? "" : Uri.UnescapeDataString(_asked[^1].AbsolutePath + _asked[^1].Query);
    }

    private static TitleFilter Tagged(params (TitleFields Field, string Value)[] tags) =>
        new() { Tags = tags.Select(t => new TitleTag(t.Field, t.Value)).ToList() };

    [Fact]
    public async Task AMovie_IsAskedForByEveryPartOfTheFilter()
    {
        var asked = await Asked(TitleKind.Movie, new DiscoverQuery(
            Tagged((TitleFields.Genres, "Drama"), (TitleFields.Keywords, "Heist"), (TitleFields.Studios, "Legendary Pictures"),
                (TitleFields.Countries, "France"), (TitleFields.AgeRating, "PG-13")) with
            {
                Genre = "Crime", MinRating = 7, Runtime = RuntimeBand.UpTo90, Language = "fr", Decade = 1990,
            }));

        Assert.StartsWith("/3/discover/movie?", asked, StringComparison.Ordinal);
        Assert.All(
            [
                "with_genres=80,18", "with_keywords=10051", "with_companies=923|77", "with_origin_country=FR", "certification_country=US",
                "certification=PG-13", "with_original_language=fr", "with_runtime.gte=1&with_runtime.lte=90", "vote_average.gte=7", "vote_count.gte=100",
                "primary_release_date.gte=1990-01-01&primary_release_date.lte=1999-12-31", "sort_by=popularity.desc",
            ],
            part => Assert.Contains(part, asked, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AShow_IsAskedForByItsNetworksId_AndNeverByAnAgeRating()
    {
        var network = Tagged((TitleFields.Studios, "HBO"));

        Assert.Contains("with_networks=49", await Asked(TitleKind.Show, new DiscoverQuery(network) { NetworkId = 49 }), StringComparison.Ordinal);
        Assert.Equal("", await Asked(TitleKind.Show, new DiscoverQuery(network)));
        Assert.Equal("", await Asked(TitleKind.Show, new DiscoverQuery(Tagged((TitleFields.AgeRating, "R")))));
    }

    [Theory]
    [InlineData(DiscoverOrder.Newest, "sort_by=first_air_date.desc", "vote_count.gte=10")]
    [InlineData(DiscoverOrder.Oldest, "sort_by=first_air_date.asc", "vote_count.gte=10")]
    [InlineData(DiscoverOrder.Rating, "sort_by=vote_average.desc", "vote_count.gte=100")]
    public async Task TheOrder_LeavesOutTitlesAlmostNobodyRated(DiscoverOrder order, string sort, string votes)
    {
        var asked = await Asked(TitleKind.Show, new DiscoverQuery(new TitleFilter(Genre: "Crime"), Order: order));

        Assert.Contains(sort, asked, StringComparison.Ordinal);
        Assert.Contains(votes, asked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(TitleFields.Writers, "Ann")]
    [InlineData(TitleFields.Producers, "Ann")]
    [InlineData(TitleFields.Collection, "The Dark Knight Collection")]
    [InlineData(TitleFields.Status, "Ended")]
    public async Task WhatTmdbCannotListBy_AsksNothing(TitleFields field, string value)
    {
        var query = new DiscoverQuery(Tagged((field, value)));

        Assert.False(query.CanAsk);
        Assert.Equal("", await Asked(TitleKind.Movie, query));
        Assert.Equal("", await Asked(TitleKind.Show, query));
    }

    [Fact]
    public async Task AnUnknownKeyword_ListsNothing_AndAKnownOneIsLookedUpOnce()
    {
        Assert.Empty((await _client.DiscoverAsync(TitleKind.Movie, new DiscoverQuery(Tagged((TitleFields.Keywords, "nobody uses this"))), Ct)).Titles);

        await _client.DiscoverAsync(TitleKind.Movie, new DiscoverQuery(Tagged((TitleFields.Keywords, "heist"))), Ct);
        await _client.DiscoverAsync(TitleKind.Show, new DiscoverQuery(Tagged((TitleFields.Keywords, "heist"))), Ct);

        Assert.Equal(2, _asked.Count(uri => uri.AbsolutePath == "/3/search/keyword"));
        Assert.Equal(2, _asked.Count(uri => uri.AbsolutePath.StartsWith("/3/discover/", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task OnlyAKind_ListsThePopularOnes_AndNoFilterAtAllAsksNothing()
    {
        Assert.Contains("sort_by=popularity.desc", await Asked(TitleKind.Movie, new DiscoverQuery(new TitleFilter(Kind: TitleKind.Movie))), StringComparison.Ordinal);
        Assert.Equal("", await Asked(TitleKind.Show, new DiscoverQuery(new TitleFilter(Kind: TitleKind.Movie))));
        Assert.Equal("", await Asked(TitleKind.Movie, new DiscoverQuery(new TitleFilter())));
    }

    [Fact]
    public async Task APersonsMovies_AreFilteredByTheirCredits_AndByDiscoverForWhatThoseLeaveOut()
    {
        var english = await _client.DiscoverAsync(TitleKind.Movie, new DiscoverQuery(new TitleFilter(Actor: "Ann", Genre: "Crime", Language: "en"), 7, Acting: true), Ct);
        Assert.Equal([10], english.Titles.Select(c => c.TmdbId));
        Assert.DoesNotContain(_asked, uri => uri.AbsolutePath.StartsWith("/3/discover/", StringComparison.Ordinal));

        var heists = new DiscoverQuery(Tagged((TitleFields.Keywords, "heist")) with { Actor = "Ann" }, 7, Acting: true);
        Assert.Equal([10], (await _client.DiscoverAsync(TitleKind.Movie, heists, Ct)).Titles.Select(c => c.TmdbId));
        Assert.Contains("with_people=7", _asked[^1].Query, StringComparison.Ordinal);
        Assert.Empty((await _client.DiscoverAsync(TitleKind.Show, heists, Ct)).Titles);
    }

    [Fact]
    public async Task UpToThreePages_AreRead_AndATitleOnTwoOfThemListedOnce()
    {
        _discovered = """{"results":[{"id":10,"title":"Ten"}],"total_pages":500}""";

        var found = await _client.DiscoverAsync(TitleKind.Movie, new DiscoverQuery(new TitleFilter(Kind: TitleKind.Movie)), Ct);

        Assert.Single(found.Titles);
        Assert.Null(found.Problem);
        Assert.Equal(3, _asked.Count);
        Assert.Contains("&page=3&", _asked[^1].Query, StringComparison.Ordinal);
        Assert.All(_asked, uri => Assert.Single(uri.Query.Split('&', '?'), part => part.StartsWith("language=", StringComparison.Ordinal))); // TMDB answers 400 to a parameter sent twice
    }

    [Fact]
    public async Task APageThatFails_KeepsTheOnesBeforeIt()
    {
        _discovered = """{"results":[{"id":10,"title":"Ten"}],"total_pages":500}""";
        _failing = 2;

        var found = await _client.DiscoverAsync(TitleKind.Movie, new DiscoverQuery(new TitleFilter(Kind: TitleKind.Movie)), Ct);

        Assert.Equal([10], found.Titles.Select(c => c.TmdbId));
        Assert.Equal((UnavailableReason.ServerError, (ApiService?)ApiService.Tmdb), (found.Problem?.Reason, found.Problem?.Service));
    }

    [Fact]
    public async Task APersonsMoviesAndShows_AreReadFromOneAnswer()
    {
        await _client.GetGenresAsync(Ct);
        var answer = new TaskCompletionSource();
        _answering = answer.Task;
        var theirs = new DiscoverQuery(new TitleFilter(Actor: "Ann", Genre: "Crime"), 7, Acting: true);

        var movies = _client.DiscoverAsync(TitleKind.Movie, theirs, Ct);
        var shows = _client.DiscoverAsync(TitleKind.Show, theirs, Ct);
        answer.SetResult();

        Assert.Equal([10, 11], (await movies).Titles.Select(c => c.TmdbId));
        Assert.Equal([20], (await shows).Titles.Select(c => c.TmdbId));
        Assert.Single(_asked, uri => uri.AbsolutePath == "/3/person/7/combined_credits");
    }

    [Fact]
    public async Task LeavingOnePage_DoesNotStopThePersonsTitlesAnotherPageWaitsFor()
    {
        var answer = new TaskCompletionSource();
        _answering = answer.Task;
        using var leaving = new CancellationTokenSource();
        var theirs = new DiscoverQuery(new TitleFilter(Actor: "Ann", Language: "en"), 7, Acting: true);

        var left = _client.DiscoverAsync(TitleKind.Movie, theirs, leaving.Token);
        var open = _client.DiscoverAsync(TitleKind.Movie, theirs, Ct);
        await leaving.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => left);
        answer.SetResult();

        Assert.Equal([10], (await open).Titles.Select(c => c.TmdbId));
    }
}
