using Microsoft.Data.Sqlite;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Imdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>OMDb's scores of a season the IMDb pack answers: asked for on request, and kept beside the pack's.</summary>
public sealed class OmdbScoresTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-omdb-scores-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _omdb = new();
    private readonly ActivityHub _hub;
    private readonly ImdbDataset _data;
    private readonly MetadataCache _cache;
    private bool _omdbKey = true;

    public OmdbScoresTests()
    {
        Directory.CreateDirectory(_dir);
        var db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        var titles = new TitleStore(db, _clock);
        _hub = new ActivityHub(_clock);
        _data = new ImdbDataset(Path.Combine(_dir, "imdb.db"));
        _cache = new MetadataCache(_tmdb, new MetadataCacheStore(db, _clock), (id, kind) => titles.ByTmdb(id, kind) is not null,
            () => RatingSource.Tmdb, new ImdbRatings(_data, _omdb, () => _omdbKey), _clock, () => true, _hub);

        var saul = new TitleDetails(60059, TitleKind.Show, "Better Call Saul", 2015, null, null, 8.7, null, 46, [2], Ongoing: false, ImdbId: "tt3032476");
        titles.Upsert(saul);
        _tmdb.OnTitle(saul).OnSeason(60059, new SeasonDetails(2,
        [
            new EpisodeDetails(2, 5, "Rebecca", 46, null, Rating: 8.2),
            new EpisodeDetails(2, 6, "Bali Ha'i", 46, null, Rating: 8.0),
        ]));
        _omdb.OnSeason("tt3032476", 2, (5, 8.9), (6, 8.5));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // The pack rates episode 6 only.
    private void LoadPack() => _data.Import(
        ImdbFiles.Ratings("tt3032476\t9.0\t700000", "tt4477554\t8.4\t21000"),
        ImdbFiles.Episodes("tt4477554\ttt3032476\t2\t6"),
        new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), ct: Ct);

    private async Task<SeasonDetails> SeasonAsync()
    {
        await _cache.GetTitleAsync(60059, TitleKind.Show, Ct);
        return await _cache.GetSeasonAsync(60059, 2, Ct);
    }

    [Fact]
    public async Task ASeasonThePackAnswered_GetsOmdbsScoresBesideIt_ForOneRequest()
    {
        LoadPack();
        var plain = await SeasonAsync();
        Assert.Empty(_omdb.SeasonCalls);
        Assert.Equal([null, 8.4], plain.Episodes.Select(e => e.ImdbRating));

        var season = await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct);

        // The pack's score still leads. OMDb's is beside it, and fills the episode the pack has nothing for.
        Assert.Equal([8.9, 8.4], season.Episodes.Select(e => e.ImdbRating));
        Assert.Equal([ImdbOrigin.Omdb, ImdbOrigin.File], season.Episodes.Select(e => e.ImdbFrom));
        Assert.Equal([8.9, 8.5], season.Episodes.Select(e => e.OmdbScore?.Value));
        Assert.Equal([("tt3032476", 2)], _omdb.SeasonCalls);

        await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct);
        Assert.Single(_omdb.SeasonCalls); // stored: asked once
        Assert.Equal([8.9, 8.5], _cache.StoredSeason(60059, 2)!.Episodes.Select(e => e.OmdbScore?.Value));
    }

    [Fact]
    public async Task WithoutAnOmdbKey_NothingIsAsked()
    {
        LoadPack();
        _omdbKey = false;
        await SeasonAsync();

        var season = await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct);

        Assert.Empty(_omdb.SeasonCalls);
        Assert.Null(season.RatingsIssue);
        Assert.Equal([null, null], season.Episodes.Select(e => e.OmdbScore?.Value));
    }

    [Fact]
    public async Task ASeasonOmdbAnsweredItself_CostsNoSecondRequest()
    {
        await SeasonAsync(); // no pack: OMDb answered
        Assert.Single(_omdb.SeasonCalls);

        var season = await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct);

        Assert.Single(_omdb.SeasonCalls);
        Assert.Equal([8.9, 8.5], season.Episodes.Select(e => e.OmdbScore?.Value));
    }

    [Fact]
    public async Task WhenOmdbCannotAnswer_TheSeasonSaysSo_AndActivityHasALine()
    {
        LoadPack();
        await SeasonAsync();
        _omdb.Unavailable = UnavailableReason.ServerError;

        var season = await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct);

        Assert.Equal(SeasonRatingsIssue.ImdbUnavailable, season.RatingsIssue);
        Assert.Equal([null, 8.4], season.Episodes.Select(e => e.ImdbRating)); // what the pack gave stays
        Assert.Equal("Couldn't load IMDb ratings for Better Call Saul.", Assert.Single(_hub.Recent).Message);

        _omdb.Unavailable = null;
        season = await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct); // asked again, as the last try got nothing
        Assert.Null(season.RatingsIssue);
        Assert.Equal([8.9, 8.5], season.Episodes.Select(e => e.OmdbScore?.Value));
        Assert.Empty(_hub.Recent);
    }

    [Fact]
    public async Task ThePackLoadedLater_KeepsTheScoreOmdbGave_BesideItsOwn()
    {
        await SeasonAsync(); // OMDb answered both episodes
        LoadPack();

        _cache.ApplyImdb(_data);

        var stored = _cache.StoredSeason(60059, 2)!;
        Assert.Equal([8.9, 8.4], stored.Episodes.Select(e => e.ImdbRating));
        Assert.Equal([ImdbOrigin.Omdb, ImdbOrigin.File], stored.Episodes.Select(e => e.ImdbFrom));
        Assert.Equal([8.9, 8.5], stored.Episodes.Select(e => e.OmdbScore?.Value));
    }

    [Fact]
    public async Task ARefreshOfTheSeason_KeepsOmdbsScores_AndAsksOmdbAgainOnTheNextRequest()
    {
        LoadPack();
        await SeasonAsync();
        await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct);

        await _cache.RefreshEpisodeRatingsAsync(60059, 2, Ct);

        Assert.Equal([8.9, 8.5], _cache.StoredSeason(60059, 2)!.Episodes.Select(e => e.OmdbScore?.Value));
        Assert.Single(_omdb.SeasonCalls); // the refresh itself asks the pack

        _omdb.OnSeason("tt3032476", 2, (5, 8.9), (6, 8.7));
        var season = await _cache.GetSeasonWithOmdbScoresAsync(60059, 2, Ct);
        Assert.Equal(2, _omdb.SeasonCalls.Count);
        Assert.Equal([8.9, 8.7], season.Episodes.Select(e => e.OmdbScore?.Value));
    }

    [Fact]
    public void AnEpisodeRatedByOmdb_ShowsOmdbsScoreInPlaceOfThePacks()
    {
        var episode = new EpisodeDetails(2, 6, "Bali Ha'i", 46, null, Rating: 8.4, VoteCount: 21000, ImdbRating: 8.4, ImdbVotes: 21000,
            TmdbRating: 8.0, RatingFrom: RatingSource.Imdb, ImdbFrom: ImdbOrigin.File)
        {
            OmdbRating = 8.5,
            OmdbVotes = 20000,
        };

        var byOmdb = episode.RatedByOmdb();

        Assert.Equal((8.5, 20000, ImdbOrigin.Omdb), (byOmdb.ImdbRating, byOmdb.ImdbVotes, byOmdb.ImdbFrom));
        Assert.Equal((8.5, 20000), (byOmdb.Rating, byOmdb.VoteCount)); // IMDb's rating leads, so the shown one follows
        Assert.False(byOmdb.ImdbFromFile);

        var packOnly = episode with { OmdbRating = null, OmdbVotes = 0 };
        Assert.Same(packOnly, packOnly.RatedByOmdb()); // OMDb gave nothing: the pack's score stays, marked as the pack's
    }
}
