using System.Net;
using System.Text;
using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Omdb;
using ReelCabin.Core.Metadata.Tmdb;
using ReelCabin.Core.Metadata.Wikidata;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>
/// One show through a change of keys, with the real clients, cache, refresher and link job over canned answers of
/// both services: found with an OMDb key only, then a TMDB key is added, then removed.
/// </summary>
public sealed class SourceSwitchTests : IDisposable
{
    private const int Key = -944947;
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-switch-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly List<string> _asked = [];
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly Connectivity _connectivity;
    private readonly MetadataSources _sources;
    private readonly MetadataCache _cache;
    private readonly MetadataRefresher _refresher;
    private readonly TmdbLinkBackfill _links;
    private string? _tmdbKey;
    private string? _omdbKey = "omdb-test";
    private bool _wikidataOn;

    public SourceSwitchTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        var hub = new ActivityHub(_clock);
        _titles = new TitleStore(_db, _clock);
        _connectivity = new Connectivity(_ => Task.FromResult(true), _clock, hub);

        var http = new HttpClient(new StubHandler((_, request) => Answer(request.RequestUri!)));
        var tmdb = new TmdbClient(http, () => _tmdbKey, hub, _clock);
        var omdb = new OmdbClient(http, () => _omdbKey, hub);
        var ids = new TitleIdStore(_db);
        var wikidata = new WikidataClient(http, () => _wikidataOn, hub, timeProvider: _clock);
        var assembler = new TitleAssembler([tmdb, omdb, wikidata], ids, new SourceAnswerStore(_db, _clock));
        _sources = new MetadataSources(tmdb, omdb, () => _tmdbKey is not null, () => _omdbKey is not null, assembler, ids, wikidata, () => _wikidataOn);
        _cache = new MetadataCache(_sources, new MetadataCacheStore(_db, _clock),
            (id, kind) => _titles.ByTmdb(id, kind) is not null, () => RatingSource.Tmdb, time: _clock);
        _refresher = new MetadataRefresher(_cache, _titles, _connectivity, hub, _clock);
        _links = new TmdbLinkBackfill(assembler, _titles, _cache.Stored,
            async (key, kind, ct) => (await _refresher.RefreshAsync(key, kind, ct)).State, () => _tmdbKey is not null, hub);
    }

    public void Dispose()
    {
        _connectivity.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private HttpResponseMessage Answer(Uri uri)
    {
        var query = Uri.UnescapeDataString(uri.Query);
        var body = uri.Host switch
        {
            "www.wikidata.org" when query.Contains("list=search", StringComparison.Ordinal) => """{"query":{"search":[{"ns":0,"title":"Q23572"}]}}""",
            "www.wikidata.org" =>
                """
                {"entities":{"Q23572":{"type":"item","id":"Q23572","labels":{"en":{"language":"en","value":"Game of Thrones"}},
                  "claims":{
                    "P31":[{"mainsnak":{"snaktype":"value","property":"P31","datavalue":{"value":{"id":"Q5398426"},"type":"wikibase-entityid"}},"rank":"normal"}],
                    "P345":[{"mainsnak":{"snaktype":"value","property":"P345","datavalue":{"value":"tt0944947","type":"string"}},"rank":"normal"}]},
                  "sitelinks":{"enwiki":{"site":"enwiki","title":"Game of Thrones"}}}}}
                """,
            "en.wikipedia.org" =>
                """{"type":"standard","extract":"Wikipedia's first paragraph.","wikibase_item":"Q23572","content_urls":{"desktop":{"page":"https://en.wikipedia.org/wiki/Game_of_Thrones"}}}""",
            "www.omdbapi.com" when query.Contains("Season=1", StringComparison.Ordinal) =>
                """
                {"Title":"Game of Thrones","Season":"1","totalSeasons":"2","Episodes":[
                  {"Title":"Winter Is Coming","Released":"2011-04-17","Episode":"1","imdbRating":"8.9","imdbID":"tt1480055"}
                ],"Response":"True"}
                """,
            "www.omdbapi.com" when query.Contains("i=tt0944947", StringComparison.Ordinal) =>
                """
                {"Title":"Game of Thrones","Year":"2011–2019","Runtime":"57 min","Genre":"Action, Drama","Director":"N/A",
                 "Writer":"David Benioff (creator)","Actors":"Emilia Clarke, Peter Dinklage","Plot":"OMDb's plot.","Language":"English",
                 "Poster":"N/A","imdbRating":"9.2","imdbVotes":"2,400,000","imdbID":"tt0944947","Type":"series","totalSeasons":"2","Response":"True"}
                """,
            _ => uri.AbsolutePath switch
            {
                "/3/find/tt0944947" => """{"movie_results":[],"tv_results":[{"id":1399,"name":"Game of Thrones"}]}""",
                "/3/tv/1399" =>
                    """
                    {"id":1399,"name":"Game of Thrones","first_air_date":"2011-04-17","last_air_date":"2019-05-19","status":"Ended",
                     "overview":"TMDB's overview.","vote_average":8.4,"vote_count":25000,"poster_path":"/got.jpg","episode_run_time":[60],
                     "seasons":[{"season_number":1},{"season_number":2}],"genres":[{"id":1,"name":"Drama"}],"original_language":"en",
                     "created_by":[{"id":9,"name":"David Benioff"}],"external_ids":{"imdb_id":"tt0944947"},
                     "aggregate_credits":{"cast":[{"id":7,"name":"Emilia Clarke","order":0}]}}
                    """,
                "/3/tv/1399/season/1" =>
                    """
                    {"season_number":1,"episodes":[{"season_number":1,"episode_number":1,"name":"Winter Is Coming",
                     "overview":"TMDB's episode text.","vote_average":8.1,"vote_count":900,"air_date":"2011-04-17","runtime":62}]}
                    """,
                "/3/search/multi" =>
                    """{"results":[{"id":1399,"media_type":"tv","name":"Game of Thrones","first_air_date":"2011-04-17","popularity":90,"vote_average":8.4,"vote_count":25000}]}""",
                _ => null,
            },
        };

        _asked.Add(uri.Host + uri.AbsolutePath);
        return body is null
            ? new HttpResponseMessage(HttpStatusCode.NotFound)
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
    }

    [Fact]
    public async Task WithNoSourceOn_NothingIsAsked()
    {
        _omdbKey = null;

        var failure = await Assert.ThrowsAsync<MetadataUnavailableException>(() => _sources.SearchAnyAsync("thrones", Ct));

        Assert.Equal((UnavailableReason.NoKey, null), (failure.Reason, failure.Service));
        Assert.Empty(_asked);
    }

    [Fact]
    public async Task AShowFoundWithoutAKey_GetsTmdbsDataWithATmdbKey_AsOneTitle()
    {
        (_omdbKey, _wikidataOn) = (null, true);
        Assert.Equal(Key, Assert.Single(await _sources.SearchAnyAsync("thrones", Ct)).TmdbId);
        var id = _titles.Upsert(await _sources.GetTitleAsync(Key, TitleKind.Show, Ct));
        var fromWikidata = await _cache.GetTitleAsync(Key, TitleKind.Show, Ct);
        var season = await _cache.GetSeasonAsync(Key, 1, Ct);
        _titles.StoreSeason(id, season, [new EpisodeDetails(1, 1, "", null, null)]);

        Assert.Equal(("Wikipedia's first paragraph.", "https://en.wikipedia.org/wiki/Game_of_Thrones"), (fromWikidata.Overview, fromWikidata.OverviewUrl));
        Assert.True(season.IsUnlisted);
        Assert.Null(_cache.StoredSeason(Key, 1)); // nothing in it to keep
        Assert.All(_asked, a => Assert.Matches("^(www.wikidata|en.wikipedia).org/", a));

        _tmdbKey = "tmdb-test";
        _clock.Advance(TimeSpan.FromMinutes(5));
        Assert.Equal(1, await _links.RunAsync(Ct));
        await new SeasonsBackfill(_cache, _titles, new ActivityHub(_clock)).RunAsync(Ct);

        var fromTmdb = _cache.Stored(Key, TitleKind.Show)!;
        Assert.Equal(("TMDB's overview.", null, "/got.jpg"), (fromTmdb.Overview, fromTmdb.OverviewUrl, fromTmdb.PosterPath));
        Assert.Equal("Winter Is Coming", _titles.GetSeason(id, 1)!.Episodes.Single().Name);
        using var connection = _db.Open();
        Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM titles"));
    }

    [Fact]
    public async Task AShowFoundThroughOmdb_GetsTmdbsDataWithATmdbKey_AndOmdbsAgainWithoutIt_AsOneTitle()
    {
        // Found and stored with only an OMDb key.
        Assert.Equal((Key, TitleKind.Show), await _sources.FindByImdbIdAsync("tt0944947", Ct));
        _titles.Upsert(await _sources.GetTitleAsync(Key, TitleKind.Show, Ct));
        var fromOmdb = await _cache.GetTitleAsync(Key, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(Key, 1, Ct);

        Assert.Equal(("OMDb's plot.", null, 9.2), (fromOmdb.Overview, fromOmdb.PosterPath, fromOmdb.ImdbRating));
        Assert.True(fromOmdb.AnsweredBy(TitleSource.Omdb));
        Assert.DoesNotContain(_asked, a => a.StartsWith(new Uri(TmdbClient.BaseUrl).Host, StringComparison.Ordinal));

        // A TMDB key is added: the same title is read from TMDB.
        _tmdbKey = "tmdb-test";
        _asked.Clear();
        _clock.Advance(TimeSpan.FromMinutes(5));

        Assert.Equal(1, await _links.RunAsync(Ct));

        var fromTmdb = _cache.Stored(Key, TitleKind.Show)!;
        Assert.Equal((Key, "TMDB's overview.", "/got.jpg", 8.4), (fromTmdb.TmdbId, fromTmdb.Overview, fromTmdb.PosterPath, fromTmdb.TmdbValue));
        Assert.True(fromTmdb.AnsweredBy(TitleSource.Tmdb));
        Assert.False(fromTmdb.AnsweredBy(TitleSource.Omdb)); // nothing was missing, so OMDb was not asked
        Assert.DoesNotContain(_asked, a => a.StartsWith("www.omdbapi.com", StringComparison.Ordinal));
        Assert.Equal("TMDB's episode text.", _cache.StoredSeason(Key, 1)!.Episodes.Single().Overview);

        var row = _titles.ByTmdb(Key, TitleKind.Show)!;
        Assert.Equal("TMDB's overview.", row.Overview);
        using (var connection = _db.Open())
        {
            Assert.Equal(1, connection.ExecuteScalar<int>("SELECT COUNT(*) FROM titles"));
        }

        // A search on TMDB gives the title the library holds, not a second one.
        Assert.Equal(Key, Assert.Single(await _sources.SearchAnyAsync("thrones", Ct)).TmdbId);

        // A second run asks nothing.
        _asked.Clear();
        Assert.Equal(0, await _links.RunAsync(Ct));
        Assert.Empty(_asked);

        // The TMDB key is removed: the title is still read, from OMDb.
        _tmdbKey = null;
        _clock.Advance(TimeSpan.FromMinutes(5));

        var outcome = await _refresher.RefreshAsync(Key, TitleKind.Show, Ct);

        Assert.Equal(RefreshState.Updated, outcome.State);
        Assert.Equal("OMDb's plot.", outcome.Details!.Overview);
        Assert.True(_cache.Stored(Key, TitleKind.Show)!.AnsweredBy(TitleSource.Omdb));
    }
}
