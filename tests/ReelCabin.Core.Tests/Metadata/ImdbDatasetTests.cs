using System.IO.Compression;
using System.Net;
using System.Text;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Metadata.Imdb;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Metadata;

/// <summary>IMDb's two files as a test writes them: tab-separated, gzipped, with the column line first.</summary>
internal static class ImdbFiles
{
    public const string RatingsHeader = "tconst\taverageRating\tnumVotes";
    public const string EpisodesHeader = "tconst\tparentTconst\tseasonNumber\tepisodeNumber";
    public const string BasicsHeader = "tconst\ttitleType\tprimaryTitle\toriginalTitle\tisAdult\tstartYear\tendYear\truntimeMinutes\tgenres";

    public static MemoryStream Ratings(params string[] rows) => Gzip(RatingsHeader, rows);

    public static MemoryStream Episodes(params string[] rows) => Gzip(EpisodesHeader, rows);

    /// <summary>An episode's row of title.basics: its number, title and year.</summary>
    public static MemoryStream Basics(params (string Id, string Title, int Year)[] rows) =>
        Gzip(BasicsHeader, [.. rows.Select(r => $"{r.Id}\ttvEpisode\t{r.Title}\t{r.Title}\t0\t{r.Year}\t\\N\t22\tComedy")]);

    public static MemoryStream Gzip(string header, params string[] rows)
    {
        var packed = new MemoryStream();
        using (var gz = new GZipStream(packed, CompressionLevel.Fastest, leaveOpen: true))
        using (var writer = new StreamWriter(gz, new UTF8Encoding(false)))
        {
            writer.Write(header + "\n");
            foreach (var row in rows) writer.Write(row + "\n");
        }

        packed.Position = 0;
        return packed;
    }
}

public sealed class ImdbDatasetTests : IDisposable
{
    private static readonly DateTimeOffset Day = new(2026, 12, 1, 6, 0, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-imdb-" + Guid.NewGuid().ToString("N"));
    private readonly ImdbDataset _data;

    public ImdbDatasetTests()
    {
        Directory.CreateDirectory(_dir);
        _data = new ImdbDataset(Path.Combine(_dir, "imdb.db"));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    // Better Call Saul (tt3032476) with two rated episodes and one IMDb has no votes for, and the film Heat.
    private ImdbDatasetInfo ImportSample() => _data.Import(
        ImdbFiles.Ratings("tt0113277\t8.3\t750000", "tt3032476\t9.0\t700000", "tt4477554\t8.4\t21000", "tt6208480\t8.2\t19000"),
        ImdbFiles.Episodes("tt4477554\ttt3032476\t2\t6", "tt6208480\ttt3032476\t4\t1", "tt9999999\ttt3032476\t4\t2"),
        Day, ct: TestContext.Current.CancellationToken);

    [Theory]
    [InlineData(1, true)]
    [InlineData(2, false)]
    public void AbsoluteNumbers_RequireASingleSeasonPackAndNoRestart(int lastSeason, bool continuous)
    {
        _data.Import(ImdbFiles.Ratings("tt0000001\t8.3\t10", "tt0000002\t7.1\t30", "tt0000003\t6.2\t50"),
            ImdbFiles.Episodes("tt0000001\ttt0388629\t1\t61", "tt0000002\ttt0388629\t1\t62", $"tt0000003\ttt0388629\t{lastSeason}\t63"),
            Day, ct: TestContext.Current.CancellationToken);
        var season = new SeasonDetails(2, [new EpisodeDetails(2, 62, "Laboon", 24, null)]);
        var scores = _data.AbsoluteRatings("tt0388629", season);
        if (continuous) Assert.Equal(7.1, scores![62].Value);
        else Assert.Null(scores);
        Assert.Null(_data.AbsoluteRatings("tt0388629", SeasonRestart()));

        static SeasonDetails SeasonRestart() => new(2, [new EpisodeDetails(2, 1, "First", 24, null)]);
    }

    [Fact]
    public void EpisodeTitles_PlaceASeasonIMDbFilesElsewhere()
    {
        // Futurama: TMDB's season 6 is IMDb's season 7.
        _data.Import(
            ImdbFiles.Ratings("tt1630889\t7.8\t2883", "tt1630890\t7.1\t2607", "tt0000009\t7.9\t1062"),
            ImdbFiles.Episodes("tt1630889\ttt0149460\t7\t1", "tt1630890\ttt0149460\t7\t2", "tt0000009\ttt0149460\t6\t2"),
            Day, ct: TestContext.Current.CancellationToken,
            basics: () => ImdbFiles.Basics(("tt1630889", "Rebirth", 2010), ("tt1630890", "In-A-Gadda-Da-Leela", 2010),
                ("tt0000009", "Bender's Big Score: Part 2", 2008), ("tt0000010", "Unrated", 2010)));
        var season = new SeasonDetails(6,
            [new EpisodeDetails(6, 1, "Rebirth", 22, new DateOnly(2010, 6, 24)), new EpisodeDetails(6, 2, "In-A-Gadda-Da-Leela", 22, new DateOnly(2010, 6, 24))]);

        var rated = _data.Rate("tt0149460", season)!;

        Assert.Equal([7.8, 7.1], rated.Episodes.Select(e => e.ImdbRating));
        Assert.All(rated.Episodes, e => Assert.Equal(7, e.ImdbSeason));
    }

    [Fact]
    public void APackLoadedWithoutTitles_IsLeftToNumbers()
    {
        ImportSample();

        Assert.Null(_data.Rate("tt3032476", new SeasonDetails(2, [new EpisodeDetails(2, 6, "Bali Ha'i", 47, null)])));
    }

    [Fact]
    public void APackFromBeforeTitles_GetsTheColumns_AndKeepsItsRatings()
    {
        var path = Path.Combine(_dir, "old.db");
        using (var old = new SqliteConnection($"Data Source={path}"))
        {
            old.Open();
            using var command = old.CreateCommand();
            command.CommandText = """
                CREATE TABLE titles (id INTEGER PRIMARY KEY, rating REAL NOT NULL, votes INTEGER NOT NULL);
                CREATE TABLE episodes (show INTEGER NOT NULL, season INTEGER NOT NULL, episode INTEGER NOT NULL, rating REAL NOT NULL,
                    votes INTEGER NOT NULL, PRIMARY KEY (show, season, episode)) WITHOUT ROWID;
                CREATE TABLE meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);
                INSERT INTO episodes VALUES (3032476, 2, 6, 8.4, 21000);
                INSERT INTO meta VALUES ('data_date', '2026-12-01T06:00:00.0000000+00:00'), ('titles', '1'), ('episodes', '1');
                """;
            command.ExecuteNonQuery();
        }

        var data = new ImdbDataset(path);

        Assert.Equal(8.4, data.Season("tt3032476", 2)[6].Value);
        Assert.Null(data.Rate("tt3032476", new SeasonDetails(2, [new EpisodeDetails(2, 6, "Bali Ha'i", 47, null)])));
    }

    [Fact]
    public void NothingLoaded_AnswersNothing()
    {
        Assert.False(_data.IsLoaded);
        Assert.Null(_data.Info);
        Assert.Null(_data.Title("tt0113277"));
        Assert.Empty(_data.Season("tt3032476", 2));
    }

    [Fact]
    public void Import_KeepsRatedTitlesByNumber_AndRatedEpisodesByShowSeasonAndNumber()
    {
        var info = ImportSample();

        Assert.Equal(new ImdbDatasetInfo(Day, Titles: 2, Episodes: 2), info);
        Assert.Equal(new ImdbRating(8.3, 750000) { From = ImdbOrigin.File }, _data.Title("tt0113277"));
        Assert.Equal(new ImdbRating(9.0, 700000) { From = ImdbOrigin.File }, _data.Title("tt3032476"));
        Assert.Null(_data.Title("tt4477554")); // an episode is found through its show
        Assert.Equal(new ImdbRating(8.4, 21000) { From = ImdbOrigin.File }, Assert.Single(_data.Season("tt3032476", 2), e => e.Key == 6).Value);
        Assert.Equal([1], _data.Season("tt3032476", 4).Keys); // episode 2 has no rating in the file
        Assert.Empty(_data.Season("tt3032476", 3));
        Assert.Null(_data.Title("nm0000134"));
    }

    [Fact]
    public void WhatWasLoaded_IsStillThere_ForTheNextStartOfTheApp()
    {
        ImportSample();

        var again = new ImdbDataset(Path.Combine(_dir, "imdb.db"));

        Assert.Equal(new ImdbDatasetInfo(Day, 2, 2), again.Info);
        Assert.Equal(8.3, again.Title("tt0113277")!.Value);
    }

    [Fact]
    public void TwoEpisodesFiledUnderOneNumber_KeepTheOneWithMoreVotes()
    {
        _data.Import(
            ImdbFiles.Ratings("tt0000002\t6.0\t10", "tt0000003\t7.5\t900", "tt0000004\t5.0\t3"),
            ImdbFiles.Episodes("tt0000002\ttt0000001\t1\t1", "tt0000003\ttt0000001\t1\t1", "tt0000004\ttt0000001\t1\t1"),
            Day, ct: TestContext.Current.CancellationToken);

        Assert.Equal(new ImdbRating(7.5, 900) { From = ImdbOrigin.File }, _data.Season("tt0000001", 1)[1]);
    }

    [Fact]
    public void AnEpisodeWithNoSeasonOrNumber_IsNotFiledAsOne()
    {
        var info = _data.Import(
            ImdbFiles.Ratings("tt0000002\t6.0\t10"), ImdbFiles.Episodes("tt0000002\ttt0000001\t\\N\t\\N"), Day, ct: TestContext.Current.CancellationToken);

        Assert.Equal(0, info.Episodes);
        Assert.Empty(_data.Season("tt0000001", 1));
    }

    [Fact]
    public void ASecondImport_ReplacesTheFirst()
    {
        ImportSample();
        var changed = 0;
        _data.Changed += () => changed++;

        var info = _data.Import(ImdbFiles.Ratings("tt0113277\t8.4\t760000"), ImdbFiles.Episodes(), Day.AddDays(1), ct: TestContext.Current.CancellationToken);

        Assert.Equal(new ImdbDatasetInfo(Day.AddDays(1), 1, 0), info);
        Assert.Equal(8.4, _data.Title("tt0113277")!.Value);
        Assert.Null(_data.Title("tt3032476"));
        Assert.Empty(_data.Season("tt3032476", 2));
        Assert.Equal(1, changed);
    }

    [Fact]
    public void AFileThatIsNotImdbs_IsRefused_AndWhatWasLoadedStays()
    {
        ImportSample();

        Assert.Throws<InvalidDataException>(() => _data.Import(
            ImdbFiles.Gzip("id\tscore", "tt0113277\t1.0"), ImdbFiles.Episodes(), Day.AddDays(1), ct: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => _data.Import(
            ImdbFiles.Ratings("tt0113277\t1.0\t5"), ImdbFiles.Gzip("something else"), Day.AddDays(1), ct: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => _data.Import(
            new MemoryStream(Encoding.UTF8.GetBytes("<html>not found</html>")), ImdbFiles.Episodes(), Day.AddDays(1), ct: TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => _data.Import(ImdbFiles.Ratings(), ImdbFiles.Episodes(), Day.AddDays(1), ct: TestContext.Current.CancellationToken));

        Assert.Equal(new ImdbDatasetInfo(Day, 2, 2), _data.Info);
        Assert.Equal(8.3, _data.Title("tt0113277")!.Value);
    }

    [Fact]
    public void ACancelPartWay_LeavesWhatWasLoaded()
    {
        ImportSample();
        using var stop = new CancellationTokenSource();
        stop.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() => _data.Import(
            ImdbFiles.Ratings("tt0113277\t1.0\t5"), ImdbFiles.Episodes(), Day.AddDays(1), ct: stop.Token));

        Assert.Equal(8.3, _data.Title("tt0113277")!.Value);
    }

    [Fact]
    public void Remove_ForgetsEverything()
    {
        ImportSample();

        _data.Remove();

        Assert.False(_data.IsLoaded);
        Assert.Null(_data.Title("tt0113277"));
        Assert.Empty(_data.Season("tt3032476", 2));
    }

    [Fact]
    public void Import_ReportsHowMuchOfTheEpisodeFileWasRead()
    {
        var episodes = ImdbFiles.Episodes("tt4477554\ttt3032476\t2\t6");
        var seen = new List<long>();

        _data.Import(ImdbFiles.Ratings("tt4477554\t8.4\t21000"), episodes, Day, new Collect(seen), ct: TestContext.Current.CancellationToken);

        Assert.Equal(episodes.Length, seen[^1]);
    }

    private sealed class Collect(List<long> into) : IProgress<long>
    {
        public void Report(long value) => into.Add(value);
    }
}

public sealed class ImdbRatingsTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-imdb-" + Guid.NewGuid().ToString("N"));
    private readonly ImdbDataset _data;
    private readonly FakeRatingLookup _omdb = new();
    private bool _omdbKey = true;

    public ImdbRatingsTests()
    {
        Directory.CreateDirectory(_dir);
        _data = new ImdbDataset(Path.Combine(_dir, "imdb.db"));
        _data.Import(
            ImdbFiles.Ratings("tt0113277\t8.3\t750000", "tt4477554\t8.4\t21000"),
            ImdbFiles.Episodes("tt4477554\ttt3032476\t2\t6"),
            new DateTimeOffset(2026, 12, 1, 0, 0, 0, TimeSpan.Zero), ct: TestContext.Current.CancellationToken);
        _omdb.OnTitle("tt0113277", 1.0).OnTitle("tt0068646", 9.2)
            .OnSeason("tt3032476", 2, (5, 8.1), (6, 1.0))
            .OnSeason("tt3032476", 3, (1, 8.6));
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private ImdbRatings Ratings => new(_data, _omdb, () => _omdbKey);

    [Fact]
    public async Task ATitleTheFileHas_CostsNoRequest()
    {
        Assert.Equal(8.3, (await Ratings.GetTitleAsync("tt0113277", Ct))!.Value);
        Assert.Empty(_omdb.TitleCalls);
    }

    [Fact]
    public async Task ATitleTheFileLacks_IsAskedOfOmdb_OnlyWithAKey()
    {
        Assert.Equal(9.2, (await Ratings.GetTitleAsync("tt0068646", Ct))!.Value);

        _omdbKey = false;
        Assert.Null(await Ratings.GetTitleAsync("tt0068646", Ct));
        Assert.Equal(["tt0068646"], _omdb.TitleCalls);
    }

    [Fact]
    public async Task ASeasonTheFileKnowsAnEpisodeOf_IsAnsweredFromTheFileAlone()
    {
        var season = await Ratings.GetSeasonAsync("tt3032476", 2, Ct);

        Assert.Equal(8.4, Assert.Single(season).Value.Value);
        Assert.Empty(_omdb.SeasonCalls);
    }

    [Fact]
    public async Task ASeasonTheFileHasNothingFor_IsAskedOfOmdb_OnlyWithAKey()
    {
        Assert.Equal([1], (await Ratings.GetSeasonAsync("tt3032476", 3, Ct)).Keys);

        _omdbKey = false;
        Assert.Empty(await Ratings.GetSeasonAsync("tt3032476", 3, Ct));
        Assert.Equal([("tt3032476", 3)], _omdb.SeasonCalls);
    }

    [Fact]
    public async Task OmdbsOwnScoresOfASeasonTheFileKnows_AreAskedOfOmdb_OnlyWithAKey()
    {
        var season = await Ratings.GetOmdbSeasonAsync("tt3032476", 2, Ct);
        Assert.Equal([8.1, 1.0], season!.OrderBy(e => e.Key).Select(e => e.Value.Value));

        _omdbKey = false;
        Assert.Null(await Ratings.GetOmdbSeasonAsync("tt3032476", 2, Ct));
        Assert.Equal([("tt3032476", 2)], _omdb.SeasonCalls);
    }
}

public sealed class ImdbDataUpdaterTests : IDisposable
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Published = new(2026, 12, 1, 5, 30, 0, TimeSpan.Zero);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-imdb-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly FakeRatingLookup _omdb = new();
    private readonly LibraryDatabase _db;
    private readonly TitleStore _titles;
    private readonly SettingsStore _settings;
    private readonly ImdbDataset _data;
    private readonly MetadataCacheStore _store;
    private readonly MetadataCache _cache;
    private readonly MetadataRefresher _refresher;
    private readonly List<string> _asked = [];
    private DateTimeOffset? _askedSince;
    private Func<string, HttpResponseMessage> _answer;

    public ImdbDataUpdaterTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _titles = new TitleStore(_db, _clock);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _settings.Update(s => s with { TmdbKey = "tmdb", RatingSource = RatingSource.Imdb });
        _data = new ImdbDataset(Path.Combine(_dir, "imdb.db"));
        _store = new MetadataCacheStore(_db, _clock);
        _cache = new MetadataCache(_tmdb, _store, (id, kind) => _titles.ByTmdb(id, kind) is not null,
            () => _settings.Load().LeadRating, new ImdbRatings(_data, _omdb, () => _settings.Load().HasOmdbKey), _clock,
            () => _settings.Load().HasImdbRatings);
        var hub = new ActivityHub(_clock);
        _refresher = new MetadataRefresher(_cache, _titles, new Connectivity(_ => Task.FromResult(true), _clock, hub), hub, _clock);
        _answer = url => url switch
        {
            ImdbDataUpdater.RatingsUrl => File(ImdbFiles.Ratings("tt0113277\t8.3\t750000", "tt3032476\t9.0\t700000", "tt4477554\t8.4\t21000")),
            ImdbDataUpdater.EpisodesUrl => File(ImdbFiles.Episodes("tt4477554\ttt3032476\t2\t6")),
            _ => File(ImdbFiles.Basics(("tt4477554", "Bali Ha'i", 2016))),
        };
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static HttpResponseMessage File(MemoryStream gz)
    {
        var reply = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(gz) };
        reply.Content.Headers.LastModified = Published;
        reply.Content.Headers.ContentLength = gz.Length;
        return reply;
    }

    private ImdbDataUpdater Updater() => new(
        new HttpClient(new StubHandler((_, request) =>
        {
            var url = request.RequestUri!.ToString();
            _asked.Add(url);
            if (url == ImdbDataUpdater.RatingsUrl) _askedSince = request.Headers.IfModifiedSince;
            return _answer(url);
        })),
        _data, _settings, _cache, _refresher, _clock, patience: TimeSpan.FromMilliseconds(200));

    private static TitleDetails Heat() =>
        new(949, TitleKind.Movie, "Heat", 1995, null, null, 7.9, null, 170, [], Ongoing: false, ImdbId: "tt0113277");

    private static TitleDetails Saul() =>
        new(60059, TitleKind.Show, "Better Call Saul", 2015, null, null, 8.7, null, 46, [2], Ongoing: false, ImdbId: "tt3032476");

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ContinuousEpisodes_ReadThePackEvenAfterACachedMiss(bool cached)
    {
        _settings.Update(s => s with { ImdbData = true });
        _data.Import(ImdbFiles.Ratings("tt0000001\t8.3\t10", "tt0000002\t7.1\t30"),
            ImdbFiles.Episodes("tt0000001\ttt0388629\t1\t61", "tt0000002\ttt0388629\t1\t62"), Published, ct: Ct);
        var show = Saul() with { TmdbId = 37854, Name = "One Piece", ImdbId = "tt0388629", SeasonNumbers = [1, 2] };
        var season = new SeasonDetails(2, [new EpisodeDetails(2, 62, "Laboon", 24, null, Rating: 7.2)]);
        var now = _clock.GetUtcNow();
        _store.PutTitle(CacheScope.Search, show, now, now);
        if (cached)
        {
            _store.PutSeason(CacheScope.Search, show.TmdbId, season, now, now);
            Assert.Equal(7.1, _cache.StoredSeason(show.TmdbId, 2)!.Episodes[0].ImdbRating);
        }
        else _tmdb.OnSeason(show.TmdbId, season);

        var result = await _cache.GetSeasonAsync(show.TmdbId, 2, Ct);
        var episode = Assert.Single(result.Episodes);
        Assert.True(episode.ImdbFromFile);
        Assert.Equal(7.1, episode.ImdbRating);
        Assert.Equal(7.1, _store.GetSeason(CacheScope.Search, show.TmdbId, 2)!.Details.Episodes[0].ImdbRating);
    }

    // Both titles in the library, stored while there was no way to get an IMDb rating.
    private async Task StoreLibraryAsync()
    {
        _titles.Upsert(Heat());
        _titles.Upsert(Saul());
        _tmdb.OnTitle(Heat()).OnTitle(Saul())
            .OnSeason(60059, new SeasonDetails(2, [new EpisodeDetails(2, 5, "Rebecca", 46, null, Rating: 8.2), new EpisodeDetails(2, 6, "Bali Ha'i", 46, null, Rating: 8.0)]));
        await _cache.GetTitleAsync(949, TitleKind.Movie, Ct);
        await _cache.GetTitleAsync(60059, TitleKind.Show, Ct);
        await _cache.GetSeasonAsync(60059, 2, Ct);
    }

    [Fact]
    public async Task Update_FetchesBothFilesFromImdb_AndGivesTheLibraryTheirRatings_WithoutAnOmdbKey()
    {
        await StoreLibraryAsync();
        using var updater = Updater();
        var changed = 0;
        updater.RatingsChanged += () => changed++;
        var steps = new List<double?>();

        var info = await updater.UpdateAsync(new Collect(steps), Ct);

        Assert.Equal([ImdbDataUpdater.RatingsUrl, ImdbDataUpdater.EpisodesUrl, ImdbDataUpdater.BasicsUrl], _asked);
        Assert.Equal(1.0, steps[^1]);
        Assert.Equal(new ImdbDatasetInfo(Published, Titles: 2, Episodes: 1), info);
        Assert.True(_settings.Load().ImdbData);
        Assert.Equal(RatingSource.Imdb, _settings.Load().LeadRating);

        var heat = _titles.ByTmdb(949, TitleKind.Movie)!;
        Assert.Equal((8.3, RatingSource.Imdb, 7.9, 8.3), (heat.Rating, heat.RatingFrom, heat.TmdbRating, heat.ImdbRating));
        var season = _cache.StoredSeason(60059, 2)!;
        Assert.Equal([null, 8.4], season.Episodes.Select(e => e.ImdbRating)); // episode 5 has no rating in the file
        Assert.Equal([false, true], season.Episodes.Select(e => e.ImdbFromFile));
        Assert.Equal(1, changed);
        Assert.Null(steps[0]);
        Assert.Equal(1.0, steps[^1]);
        Assert.Empty(_omdb.TitleCalls);
        Assert.Empty(_omdb.SeasonCalls);
    }

    [Fact]
    public async Task ATitleOpenedAfterTheFileLoaded_GetsItsImdbRatingFromTheFile()
    {
        using var updater = Updater();
        await updater.UpdateAsync(null, Ct);
        _tmdb.OnTitle(Heat());

        var title = await _cache.GetTitleAsync(949, TitleKind.Movie, Ct);

        Assert.Equal(8.3, title.ImdbRating);
        Assert.Empty(_omdb.TitleCalls);
    }

    [Fact]
    public async Task ARatingTheFileLacks_IsNotTakenAway()
    {
        await StoreLibraryAsync();
        _settings.Update(s => s with { OmdbKey = "omdb" });
        _omdb.OnSeason("tt3032476", 2, (5, 8.9));
        _clock.Advance(TimeSpan.FromDays(40));
        await _cache.GetSeasonAsync(60059, 2, Ct); // OMDb gave episode 5 its score
        Assert.Equal(8.9, _cache.StoredSeason(60059, 2)!.Episodes[0].ImdbRating);

        using var updater = Updater();
        await updater.UpdateAsync(null, Ct);

        Assert.Equal([8.9, 8.4], _cache.StoredSeason(60059, 2)!.Episodes.Select(e => e.ImdbRating));
        Assert.Equal([ImdbOrigin.Omdb, ImdbOrigin.File], _cache.StoredSeason(60059, 2)!.Episodes.Select(e => e.ImdbFrom));
    }

    [Fact]
    public async Task Reconcile_MarksAStoredScoreTheFileHas_AsTheFiles()
    {
        await StoreLibraryAsync();
        using var updater = Updater();
        await updater.UpdateAsync(null, Ct);
        var stored = _cache.StoredSeason(60059, 2)!;
        _store.PutSeason(CacheScope.Library, 60059, stored with { Episodes = stored.Episodes.Select(e => e with { ImdbFrom = null }).ToList() },
            Published, Published); // stored before the origin was recorded
        var changed = 0;
        updater.RatingsChanged += () => changed++;

        updater.Reconcile();

        Assert.Equal([null, ImdbOrigin.File], _cache.StoredSeason(60059, 2)!.Episodes.Select(e => e.ImdbFrom));
        Assert.Equal(1, changed);

        updater.Reconcile();
        Assert.Equal(1, changed); // nothing left to mark
    }

    // The files are some 300 MB, and IMDb publishes them once a day.
    [Fact]
    public async Task FilesImdbHasNotChanged_AreNotDownloadedAgain()
    {
        using var updater = Updater();
        var first = await updater.UpdateAsync(null, Ct);
        Assert.Null(_askedSince);
        _asked.Clear();
        _answer = _ => new HttpResponseMessage(HttpStatusCode.NotModified);

        Assert.Equal(first, await updater.UpdateAsync(null, Ct));

        Assert.Equal(Published, _askedSince);
        Assert.Equal([ImdbDataUpdater.RatingsUrl], _asked);
        Assert.Equal(8.3, _data.Title("tt0113277")!.Value);
    }

    [Theory]
    [InlineData(ImdbDataUpdater.RatingsUrl)]
    [InlineData(ImdbDataUpdater.EpisodesUrl)]
    [InlineData(ImdbDataUpdater.BasicsUrl)]
    public async Task ADownloadThatStopsArriving_IsGivenUpOn(string stalls)
    {
        var answer = _answer;
        _answer = url => url == stalls ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream()) } : answer(url);
        using var updater = Updater();

        await Assert.ThrowsAsync<HttpRequestException>(() => updater.UpdateAsync(null, Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct));

        Assert.False(_data.IsLoaded);
    }

    [Fact]
    public async Task ACancelledDownload_EndsWhileNothingArrives()
    {
        using var cancel = new CancellationTokenSource();
        var answer = _answer;
        _answer = url =>
        {
            if (url != ImdbDataUpdater.BasicsUrl) return answer(url);

            cancel.CancelAfter(TimeSpan.FromMilliseconds(20)); // sooner than the updater gives up by itself
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new SilentStream()) };
        };
        using var updater = Updater();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => updater.UpdateAsync(null, cancel.Token).WaitAsync(TimeSpan.FromSeconds(10), Ct));
    }

    /// <summary>A connection that is open and sends nothing.</summary>
    private sealed class SilentStream : Stream
    {
        private readonly ManualResetEventSlim _never = new();

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override int Read(byte[] buffer, int offset, int count)
        {
            _never.Wait(CancellationToken.None);
            return 0;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        protected override void Dispose(bool disposing)
        {
            _never.Set(); // lets a read go that nothing else could end
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Fact]
    public async Task ADownloadThatFails_LeavesWhatWasLoaded_AndTheSetting()
    {
        using var updater = Updater();
        await updater.UpdateAsync(null, Ct);

        _answer = _ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
        await Assert.ThrowsAsync<HttpRequestException>(() => updater.UpdateAsync(null, Ct));

        _answer = url => url == ImdbDataUpdater.RatingsUrl
            ? File(new MemoryStream(Encoding.UTF8.GetBytes("<html>moved</html>")))
            : File(ImdbFiles.Episodes());
        await Assert.ThrowsAsync<InvalidDataException>(() => updater.UpdateAsync(null, Ct));

        Assert.Equal(8.3, _data.Title("tt0113277")!.Value);
        Assert.True(_settings.Load().ImdbData);
    }

    [Fact]
    public async Task Remove_TurnsTheSettingOff_AndKeepsTheRatingsAlreadyStored()
    {
        await StoreLibraryAsync();
        using var updater = Updater();
        await updater.UpdateAsync(null, Ct);

        updater.Remove();

        Assert.False(_data.IsLoaded);
        Assert.False(_settings.Load().ImdbData);
        Assert.Equal(RatingSource.Tmdb, _settings.Load().LeadRating); // no way to get IMDb ratings is left
        Assert.Equal(8.3, _titles.ByTmdb(949, TitleKind.Movie)!.ImdbRating);
    }

    [Fact]
    public async Task Reconcile_FollowsTheFileOnDisk()
    {
        await StoreLibraryAsync();
        _data.Import(ImdbFiles.Ratings("tt0113277\t8.3\t750000"), ImdbFiles.Episodes(), Published, ct: TestContext.Current.CancellationToken); // copied in while the app was closed
        using var updater = Updater();

        updater.Reconcile();
        Assert.True(_settings.Load().ImdbData);
        Assert.Equal(8.3, _titles.ByTmdb(949, TitleKind.Movie)!.ImdbRating);

        _data.Remove();
        updater.Reconcile();
        Assert.False(_settings.Load().ImdbData);
    }

    [Fact]
    public async Task LiveFiles_StillLoad_AndHoldAKnownEpisode()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("REELCABIN_CHECK_IMDB_FILES") == "1",
            "Set REELCABIN_CHECK_IMDB_FILES=1 to download IMDb's two rating files (tens of megabytes).");

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        using var updater = new ImdbDataUpdater(http, _data, _settings, _cache, _refresher, TimeProvider.System);
        var started = System.Diagnostics.Stopwatch.StartNew();

        var info = await updater.UpdateAsync(null, TestContext.Current.CancellationToken);

        TestContext.Current.SendDiagnosticMessage(
            $"IMDb files: {info.Titles} titles, {info.Episodes} episodes, data of {info.DataDate:u}, {started.Elapsed.TotalSeconds:0} s, " +
            $"{new FileInfo(Path.Combine(_dir, "imdb.db")).Length / 1_000_000} MB");
        Assert.True(info.Titles > 500_000, $"{info.Titles} titles");
        Assert.True(info.Episodes > 500_000, $"{info.Episodes} episodes");
        Assert.NotNull(_data.Title("tt0113277")); // Heat
        Assert.True(_data.Season("tt3032476", 2).ContainsKey(6)); // Better Call Saul, "Bali Ha'i"
    }

    private sealed class Collect(List<double?> into) : IProgress<ImdbDownloadProgress>
    {
        public void Report(ImdbDownloadProgress value) => into.Add(value.Fraction);
    }
}

public sealed class ImdbDataSettingsTests
{
    [Theory]
    [InlineData("tmdb", null, false, false)]
    [InlineData("tmdb", "omdb", false, true)]
    [InlineData("tmdb", null, true, true)]
    [InlineData(null, null, true, true)]
    public void ImdbRatings_AreAtHand_WithAnOmdbKeyOrTheFile(string? tmdb, string? omdb, bool file, bool expected) =>
        Assert.Equal(expected, new AppSettings { TmdbKey = tmdb, OmdbKey = omdb, ImdbData = file }.HasImdbRatings);

    [Fact]
    public void ATmdbKeyAndTheFile_AreBothSources_SoTheChoicesApply()
    {
        var settings = new AppSettings
        {
            TmdbKey = "tmdb", ImdbData = true, RatingSource = RatingSource.Imdb, Ratings = new RatingVisibility { Tmdb = false },
        };

        Assert.Equal(RatingSource.Imdb, settings.LeadRating);
        Assert.False(settings.VisibleRatings.Tmdb);
        Assert.Equal(RatingSource.Tmdb, (settings with { ImdbData = false }).LeadRating);
        Assert.True((settings with { ImdbData = false }).VisibleRatings.Tmdb); // one source: it can't be switched off
    }
}
