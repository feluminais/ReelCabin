using System.Net;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Settings;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class ProviderLinksTests
{
    [Theory]
    [InlineData(60059, RatingSource.Imdb, "tt3032476", "https://www.imdb.com/title/tt3032476/episodes?season=2")]
    [InlineData(-3032476, RatingSource.Imdb, null, "https://www.imdb.com/title/tt3032476/episodes?season=2")]
    [InlineData(60059, RatingSource.Tmdb, null, "https://www.themoviedb.org/tv/60059/season/2")]
    [InlineData(60059, RatingSource.Imdb, "tt3032476/ratings/", null)]
    [InlineData(-3032476, RatingSource.Tmdb, null, null)]
    public void EpisodeList_IsTheProvidersPageOfThatSeason(int show, RatingSource source, string? imdbId, string? expected) =>
        Assert.Equal(expected, ProviderLinks.EpisodeList(source, show, imdbId, season: 2));

    [Theory]
    [InlineData(949, TitleKind.Movie, RatingSource.Tmdb, null, "https://www.themoviedb.org/movie/949")]
    [InlineData(60059, TitleKind.Show, RatingSource.Tmdb, null, "https://www.themoviedb.org/tv/60059")]
    [InlineData(949, TitleKind.Movie, RatingSource.Imdb, "tt0113277", "https://www.imdb.com/title/tt0113277/")]
    [InlineData(-113277, TitleKind.Movie, RatingSource.Imdb, null, "https://www.imdb.com/title/tt0113277/")]
    [InlineData(949, TitleKind.Movie, RatingSource.Imdb, null, null)]
    [InlineData(949, TitleKind.Movie, RatingSource.Imdb, "tt01/../x", null)]
    [InlineData(-113277, TitleKind.Movie, RatingSource.Tmdb, null, null)]
    public void Title_IsTheProvidersPageOfIt(int id, TitleKind kind, RatingSource source, string? imdbId, string? expected) =>
        Assert.Equal(expected, ProviderLinks.Title(source, kind, id, imdbId));

    [Theory]
    [InlineData(RatingSource.Imdb)]
    [InlineData(RatingSource.Tmdb)]
    public async Task LiveEpisodeList_StillContainsTheKnownShowAndEpisode(RatingSource source)
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("REELCABIN_CHECK_PROVIDER_LINKS") == "1",
            "Set REELCABIN_CHECK_PROVIDER_LINKS=1 to check the public IMDb and TMDB pages.");

        var address = ProviderLinks.EpisodeList(source, 60059, "tt3032476", season: 2)!;
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US");
        var ct = TestContext.Current.CancellationToken;
        using var response = await client.GetAsync(new Uri(address), ct);
        if (source == RatingSource.Imdb && response.StatusCode == HttpStatusCode.Accepted
            && response.Headers.TryGetValues("x-amzn-waf-action", out var actions) && actions.Contains("challenge", StringComparer.Ordinal))
            Assert.Skip("IMDb returned a browser challenge instead of the episode page.");
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{address} returned {(int)response.StatusCode}.");
        var page = await response.Content.ReadAsStringAsync(ct);
        Assert.Contains("Better Call Saul", page, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Bali Ha", page, StringComparison.OrdinalIgnoreCase);
    }
}
