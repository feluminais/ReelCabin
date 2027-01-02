using System.Globalization;
using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

public sealed class LocalLibraryTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly List<TempLibrary> _extraLibs = [];
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-library-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly FolderStore _folders;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly List<string> _recycled = [];
    private DriveType _driveType = DriveType.Fixed;
    private readonly LocalLibrary _library;
    private int _changed;

    public LocalLibraryTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _folders = new FolderStore(_db, _clock);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = _folders.Add(_lib.Root);
        _library = new LocalLibrary(_db, _tmdb, Recycle, _clock, _ => _driveType);
        _library.Changed += () => _changed++;
    }

    public void Dispose()
    {
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        foreach (var lib in _extraLibs) lib.Dispose();
        _lib.Dispose();
    }

    /// <summary>The injected Recycle Bin: records the call and does not touch the file.</summary>
    private RecycleResult Recycle(string path)
    {
        _recycled.Add(path);
        return RecycleResult.Recycled;
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- Seeding ----

    private Task<ScanResult> Scan() => _scanner.ScanAsync(_folder, Ct);

    private MediaFileRow Row(string relPath) => _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath);

    private int ShowTitle(string name, int tmdbId, params int[] episodesPerSeason)
    {
        var id = _titles.Upsert(new TitleDetails(
            tmdbId, TitleKind.Show, name, 2015, null, $"About {name}.", 8.5, $"/{tmdbId}.jpg", 45,
            episodesPerSeason.Select((_, i) => i + 1).ToList()));
        for (var s = 0; s < episodesPerSeason.Length; s++)
        {
            _titles.UpsertEpisodes(id, new SeasonDetails(
                s + 1,
                Enumerable.Range(1, episodesPerSeason[s])
                    .Select(n => new EpisodeDetails(s + 1, n, $"{name} episode {n}", 45, null)).ToList()));
        }

        return id;
    }

    private int MovieTitle(string name, int tmdbId, int year = 2020) =>
        _titles.Upsert(new TitleDetails(tmdbId, TitleKind.Movie, name, year, null, $"About {name}.", 7.0, $"/{tmdbId}.jpg", 100, []));

    /// <summary>Creates the file, scans, and links it to the title and the given (season, number) episodes.</summary>
    private async Task<int> Linked(string relPath, int titleId, params (int Season, int Number)[] episodes)
    {
        if (!File.Exists(_lib.PathOf(relPath)))
        {
            _lib.File(relPath, 4096);
            await Scan();
        }

        var file = Row(relPath);
        Assert.True(_matches.SetMatch(file.Id, titleId, _titles.EpisodeIds(titleId, episodes), 1.0, "auto"));
        return file.Id;
    }

    private void Sql(string sql, object? args = null)
    {
        using var conn = _db.Open();
        conn.Execute(sql, args);
    }

    private T Scalar<T>(string sql, object? args = null)
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<T>(sql, args)!;
    }

    private static string Utc(int hour, int minute = 0) =>
        new DateTime(2026, 10, 27, hour, minute, 0, DateTimeKind.Utc).ToString("O", CultureInfo.InvariantCulture);

    /// <summary>A play stored as the progress store does: a finished file also marks what it holds watched.</summary>
    private void Played(int fileId, double position, double duration, bool watched, int hour, int minute = 0)
    {
        using var conn = _db.Open();
        using var transaction = conn.BeginTransaction();
        conn.Execute(
            """
            INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played, updated_at, watched_at, duration_at)
            VALUES (1, @fileId, @position, @duration, @watched, @at, @at, @at, @at)
            ON CONFLICT(user_id, file_id) DO UPDATE SET position_s = excluded.position_s, duration_s = excluded.duration_s,
                watched = excluded.watched, last_played = excluded.last_played, updated_at = excluded.updated_at,
                watched_at = excluded.watched_at, duration_at = excluded.duration_at
            """,
            new { fileId, position, duration, watched = watched ? 1 : 0, at = Utc(hour, minute) }, transaction);
        if (watched) WatchHistory.Mark(conn, transaction, LibraryDatabase.OwnerId, [fileId], Utc(hour, minute));
        transaction.Commit();
    }

    private void SeenAt(int fileId, int hour) =>
        Sql("UPDATE files SET first_seen = @at WHERE id = @fileId", new { fileId, at = Utc(hour) });

    // ---- Continue watching ----

    [Fact]
    public async Task ContinueWatching_InProgressAndNextEpisodes_ByLastPlayed()
    {
        var saul = ShowTitle("Better Call Saul", 60059, 4);
        var s1e1 = await Linked(@"Saul\Season 1\Saul.S01E01.mkv", saul, (1, 1));
        var s1e2 = await Linked(@"Saul\Season 1\Saul.S01E02.mkv", saul, (1, 2));
        var s1e3 = await Linked(@"Saul\Season 1\Saul.S01E03.mkv", saul, (1, 3));
        var s1e4 = await Linked(@"Saul\Season 1\Saul.S01E04.mkv", saul, (1, 4));
        Played(s1e1, 0, 2700, true, 8);
        Played(s1e2, 0, 2700, true, 9);
        Played(s1e3, 0, 2700, true, 10);

        var heat = await Linked(@"Heat (1995).mkv", MovieTitle("Heat", 949, 1995));
        Played(heat, 600, 7200, false, 11);

        var lost = ShowTitle("Lost", 4607, 2);
        await Linked(@"Lost\Season 1\Lost.S01E01.mkv", lost, (1, 1));
        var lostE2 = await Linked(@"Lost\Season 1\Lost.S01E02.mkv", lost, (1, 2));
        Played(lostE2, 300, 2700, false, 9, 30);

        // A row left by a player that opened and closed at once is not "in progress".
        var ghost = await Linked(@"Ghost.2001.mkv", MovieTitle("Ghost", 251, 2001));
        Played(ghost, 0.5, 6000, false, 12);

        // A finished movie has nothing after it.
        var klaus = await Linked(@"Klaus (2019).mkv", MovieTitle("Klaus", 508439, 2019));
        Played(klaus, 5000, 5400, true, 12, 30);

        var items = _library.ContinueWatching(10);

        Assert.Equal([heat, s1e4, lostE2], items.Select(i => i.FileId));
        var next = items[1];
        Assert.True(next.IsNext);
        Assert.Equal("S01E04", next.EpisodeLabel);
        Assert.Equal("Better Call Saul episode 4", next.EpisodeName);
        Assert.Equal("Better Call Saul", next.TitleName);
        Assert.Equal("/60059.jpg", next.PosterPath);
        Assert.Equal(0, next.PositionS);
        Assert.Equal(saul, next.TitleId);

        Assert.False(items[0].IsNext);
        Assert.Null(items[0].EpisodeLabel);
        Assert.Equal(600, items[0].PositionS);
        Assert.Equal(7200, items[0].DurationS);
        Assert.Equal("S01E02", items[2].EpisodeLabel);
        Assert.Equal(300, items[2].PositionS);

        Assert.Equal([heat, s1e4], _library.ContinueWatching(2).Select(i => i.FileId));
    }

    [Fact]
    public async Task ContinueWatching_CarriesTheRatingOfTheShowOrMovie()
    {
        var show = ShowTitle("Better Call Saul", 60059, 1);
        var episode = await Linked(@"Saul\Saul.S01E01.mkv", show, (1, 1));
        Played(episode, 300, 2700, false, 9);
        var movie = await Linked(@"Heat (1995).mkv", MovieTitle("Heat", 949, 1995));
        Played(movie, 600, 7200, false, 8);

        Sql("UPDATE titles SET imdb_rating = 9.1 WHERE id = @show", new { show });

        var items = _library.ContinueWatching(10);

        Assert.Equal([(8.5, RatingSource.Tmdb), (7.0, RatingSource.Tmdb)], items.Select(i => (i.Rating!.Value, i.RatingFrom!.Value)));
        Assert.Equal([(8.5, 9.1), (7.0, null)], items.Select(i => (i.TmdbRating!.Value, i.ImdbRating)));
        var card = _library.RecentlyAdded(10).Single(c => c.TitleId == show);
        Assert.Equal((8.5, 9.1), (card.TmdbRating!.Value, card.ImdbRating!.Value));
    }

    [Fact]
    public async Task HomeCards_CarryThePublishedShowTotalWithOnlyOneEpisodeOnDisk()
    {
        var show = ShowTitle("Lost", 4607, 2);
        _titles.Upsert(new TitleDetails(4607, TitleKind.Show, "Lost", 2004, null, null, 8.5, null, 45, [1], Facts: new TitleFacts([], [], [], EpisodeCount: 121)));
        var episode = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        Played(episode, 300, 2700, false, 9);

        Assert.Equal(121, Assert.Single(_library.ContinueWatching(10)).EpisodeCount);
        Assert.Equal(121, Assert.Single(_library.RecentlyAdded(10)).Facts!.EpisodeCount);
    }

    [Theory]
    [InlineData("S01E03", "1x3")]
    [InlineData("S01E01-E02", "1x1 1x2")]
    [InlineData("S05E15-E17", "5x15 5x16 5x17")]
    [InlineData("S05E15, E17", "5x15 5x17")]
    [InlineData("S05E15-E16, E18", "5x15 5x16 5x18")]
    [InlineData("S08E50, S09E01-E02", "8x50 9x1 9x2")]
    public void NumbersLabel_NamesEveryGap(string expected, string episodes)
    {
        var numbers = episodes.Split(' ').Select(e => e.Split('x')).Select(e => (int.Parse(e[0]), int.Parse(e[1]))).ToList();

        Assert.Equal(expected, LocalLibrary.NumbersLabel(numbers));
    }

    [Fact]
    public async Task ContinueWatching_AfterMultiEpisodeFile_ShowsNextAfterLastSegment()
    {
        var show = ShowTitle("SpongeBob SquarePants", 387, 5);
        var both = await Linked(@"SpongeBob\SpongeBob.S01E01-E02.mkv", show, (1, 1), (1, 2));
        var e3 = await Linked(@"SpongeBob\SpongeBob.S01E03.mkv", show, (1, 3));
        await Linked(@"SpongeBob\SpongeBob.S01E04.mkv", show, (1, 4));

        // In progress: the row labels the whole range.
        Played(both, 400, 1320, false, 10);
        var inProgress = Assert.Single(_library.ContinueWatching(10));
        Assert.Equal("S01E01-E02", inProgress.EpisodeLabel);
        Assert.False(inProgress.IsNext);

        // Finished: the next episode is the one after the last segment.
        Played(both, 0, 1320, true, 10);
        var item = Assert.Single(_library.ContinueWatching(10));

        Assert.Equal(e3, item.FileId);
        Assert.Equal("S01E03", item.EpisodeLabel);
        Assert.True(item.IsNext);
    }

    [Fact]
    public async Task ContinueWatching_FinishedLastEpisode_ShowsNothing()
    {
        var show = ShowTitle("Short Show", 1, 2);
        await Linked(@"Short\Short.S01E01.mkv", show, (1, 1));
        var last = await Linked(@"Short\Short.S01E02.mkv", show, (1, 2));
        Played(last, 0, 2000, true, 10);

        Assert.Empty(_library.ContinueWatching(10));
    }

    [Fact]
    public async Task ContinueWatching_SkipsHiddenAndWatchedNextEpisodes()
    {
        var show = ShowTitle("Skippy", 5, 4);
        var e1 = await Linked(@"Skippy\Skippy.S01E01.mkv", show, (1, 1));
        var e2 = await Linked(@"Skippy\Skippy.S01E02.mkv", show, (1, 2));
        var e3 = await Linked(@"Skippy\Skippy.S01E03.mkv", show, (1, 3));
        var e4 = await Linked(@"Skippy\Skippy.S01E04.mkv", show, (1, 4));
        Played(e1, 0, 2000, true, 10);
        Played(e3, 0, 2000, true, 8);
        _library.SetHidden(TargetKind.File, e2, true);

        Assert.Equal(e4, Assert.Single(_library.ContinueWatching(10)).FileId);

        _library.SetHidden(TargetKind.Title, show, true);
        Assert.Empty(_library.ContinueWatching(10));
    }

    [Fact]
    public async Task ResetTitles_Movie_ForgetsItsProgressAndLeavesContinueWatching()
    {
        var heatTitle = MovieTitle("Heat", 949, 1995);
        var heat = await Linked(@"Heat (1995).mkv", heatTitle);
        var copy = await Linked(@"Heat (1995) 4K.mkv", heatTitle);
        Played(heat, 600, 7200, false, 11);
        Played(copy, 7000, 7200, true, 9);
        var titleId = _library.ContinueWatching(10).Single().TitleId;
        _changed = 0;

        _library.ResetTitles([titleId]);

        Assert.Empty(_library.ContinueWatching(10));
        Assert.Equal(1, _changed);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM progress WHERE watched = 1 OR position_s > 0"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_watched"));
        Assert.False(_library.Title(titleId)!.Watched);
        // When it was played stays, as resetting one file keeps it.
        Assert.Equal(Utc(11), Scalar<string>("SELECT last_played FROM progress WHERE file_id = @heat", new { heat }));
    }

    [Fact]
    public async Task ResetTitles_Show_ForgetsEveryEpisodeAndItsOwnMark()
    {
        var show = ShowTitle("Skippy", 5, 4);
        var e1 = await Linked(@"Skippy\Skippy.S01E01.mkv", show, (1, 1));
        var e2 = await Linked(@"Skippy\Skippy.S01E02.mkv", show, (1, 2));
        var other = ShowTitle("Other", 6, 2);
        var o1 = await Linked(@"Other\Other.S01E01.mkv", other, (1, 1));
        Played(e1, 0, 2000, true, 10);
        Played(e2, 300, 2000, false, 11);
        Played(o1, 0, 2000, true, 12);
        _library.SetShowWatched(show, true);
        // An episode watched on a file that is gone keeps its mark with no file.
        var gone = Scalar<int>("SELECT id FROM episodes WHERE title_id = @show AND number = 3", new { show });
        Sql("INSERT INTO episode_watched(user_id, episode_id, watched_at) VALUES (1, @gone, @at)", new { gone, at = Utc(9) });

        _library.ResetTitles([show]);

        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id IN (@e1, @e2) AND (watched = 1 OR position_s > 0)", new { e1, e2 }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_watched WHERE title_id = @show", new { show }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM episode_watched e JOIN episodes ep ON ep.id = e.episode_id WHERE ep.title_id = @show", new { show }));
        // Another show keeps what was watched of it.
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @o1 AND watched = 1", new { o1 }));
        Assert.DoesNotContain(_library.ContinueWatching(10), i => i.TitleId == show);
    }

    [Fact]
    public async Task ResetTitles_TitleNotInTheLibrary_ChangesNothing()
    {
        var klaus = await Linked(@"Klaus (2019).mkv", MovieTitle("Klaus", 508439, 2019));
        Played(klaus, 5000, 5400, true, 12);
        _changed = 0;

        _library.ResetTitles([9999]);
        _library.ResetTitles([]);

        Assert.Equal(0, _changed);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM progress WHERE watched = 1"));
    }

    [Fact]
    public async Task DismissRecent_TakesTheTitleOffRecentlyAddedOnly()
    {
        var heat = await Linked(@"Heat (1995).mkv", MovieTitle("Heat", 949, 1995));
        var klaus = await Linked(@"Klaus (2019).mkv", MovieTitle("Klaus", 508439, 2019));
        SeenAt(heat, 8);
        SeenAt(klaus, 10);
        var heatId = Scalar<int>("SELECT id FROM titles WHERE name = 'Heat'");
        _changed = 0;

        _library.DismissRecent(heatId);

        Assert.Equal(["Klaus"], _library.RecentlyAdded(10).Select(c => c.Name));
        Assert.Equal(1, _changed);
        // The Movies page lists it as before.
        Assert.Equal(["Klaus", "Heat"], _library.Titles(TitleKind.Movie, TitleSort.DateAdded, false).Select(c => c.Name));
    }

    [Fact]
    public async Task DismissRecent_ReturnsWhenAFileOfTheTitleIsAddedLater()
    {
        var show = ShowTitle("Growing Show", 9, 3);
        var e1 = await Linked(@"Growing\Growing.S01E01.mkv", show, (1, 1));
        SeenAt(e1, 6);
        _library.DismissRecent(show);

        Assert.Empty(_library.RecentlyAdded(10));

        var e2 = await Linked(@"Growing\Growing.S01E02.mkv", show, (1, 2));
        SeenAt(e2, 18);
        Assert.Equal(["Growing Show"], _library.RecentlyAdded(10).Select(c => c.Name));
    }

    [Fact]
    public async Task DismissRecent_TitleNotOnTheList_ChangesNothing()
    {
        await Linked(@"Klaus (2019).mkv", MovieTitle("Klaus", 508439, 2019));
        var klaus = Scalar<int>("SELECT id FROM titles LIMIT 1");
        _library.SetHidden(TargetKind.Title, klaus, true);
        _changed = 0;

        _library.DismissRecent(klaus);
        _library.DismissRecent(9999);

        Assert.Equal(0, _changed);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM recent_dismissed"));
    }

    // ---- Recently added ----

    [Fact]
    public async Task RecentlyAdded_ExcludesUnidentifiedShowsBeforeApplyingLimit()
    {
        var identified = await Linked("Known.mkv", MovieTitle("Known", 1));
        var provisional = _titles.UpsertProvisional("Unknown", TitleKind.Show, null);
        var unknown = await Linked(@"Unknown\S01E01.mkv", provisional);
        SeenAt(identified, 8);
        SeenAt(unknown, 20);

        Assert.Equal(["Known"], _library.RecentlyAdded(1).Select(c => c.Name));
        Assert.Contains(_library.Titles(TitleKind.Show, TitleSort.DateAdded, false), c => c.TitleId == provisional);
    }

    [Fact]
    public async Task RecentlyAdded_SortsByFirstSeen()
    {
        var old = await Linked(@"Old.Film.2001.mkv", MovieTitle("Old Film", 1, 2001));
        var mid = await Linked(@"Mid.Film.2010.mkv", MovieTitle("Mid Film", 2, 2010));
        var fresh = await Linked(@"Fresh.Film.2024.mkv", MovieTitle("Fresh Film", 3, 2024));
        SeenAt(old, 8);
        SeenAt(mid, 12);
        SeenAt(fresh, 20);

        Assert.Equal(["Fresh Film", "Mid Film", "Old Film"], _library.RecentlyAdded(int.MaxValue).Select(c => c.Name));
        Assert.Equal(["Fresh Film", "Mid Film"], _library.RecentlyAdded(2).Select(c => c.Name));
        Assert.Equal(["Fresh Film", "Mid Film", "Old Film"], _library.Titles(TitleKind.Movie, TitleSort.DateAdded, false).Select(c => c.Name));
    }

    [Fact]
    public async Task RecentlyAdded_ShowUsesItsNewestFile()
    {
        var show = ShowTitle("Growing Show", 9, 3);
        var e1 = await Linked(@"Growing\Growing.S01E01.mkv", show, (1, 1));
        var e2 = await Linked(@"Growing\Growing.S01E02.mkv", show, (1, 2));
        var film = await Linked(@"Middle.Film.mkv", MovieTitle("Middle Film", 10));
        SeenAt(e1, 6);
        SeenAt(film, 12);
        SeenAt(e2, 18);

        Assert.Equal(["Growing Show", "Middle Film"], _library.RecentlyAdded(10).Select(c => c.Name));
    }

    // ---- Titles and pages ----

    [Fact]
    public async Task Titles_FilterByKindAndSort()
    {
        await Linked(@"b.mkv", MovieTitle("The Beta", 1, 2005));
        await Linked(@"a.mkv", MovieTitle("Alpha", 2, 2015));
        await Linked(@"c.mkv", MovieTitle("Gamma", 3));
        Sql("UPDATE titles SET year = NULL WHERE name = 'Gamma'");
        var show = ShowTitle("Some Show", 4, 1);
        await Linked(@"Show\Show.S01E01.mkv", show, (1, 1));

        Assert.Equal(["Alpha", "The Beta", "Gamma"], _library.Titles(TitleKind.Movie, TitleSort.Name, false).Select(c => c.Name));
        Assert.Equal(["Alpha", "The Beta", "Gamma"], _library.Titles(TitleKind.Movie, TitleSort.Year, false).Select(c => c.Name));
        Assert.Equal(["Some Show"], _library.Titles(TitleKind.Show, TitleSort.Name, false).Select(c => c.Name));
    }

    [Fact]
    public async Task Title_CarriesWhenItsDataLastCameFromTheSource()
    {
        var cache = new MetadataCacheStore(_db, _clock);
        var library = new LocalLibrary(_db, _tmdb, Recycle, _clock, _ => _driveType, cache: cache);
        var withCache = ShowTitle("Cached", 100, 1);
        var legacy = ShowTitle("Legacy", 101, 1);
        await Linked(@"Cached\Cached.S01E01.mkv", withCache, (1, 1));
        await Linked(@"Legacy\Legacy.S01E01.mkv", legacy, (1, 1));
        var fetched = _clock.GetUtcNow().AddHours(-5);
        cache.PutTitle(CacheScope.Library, new TitleDetails(100, TitleKind.Show, "Cached", 2015, null, null, 8.5, null, 45, [1]), fetched, null);

        // The cache's time wins. A title it has nothing for falls back to when the library row was written.
        Assert.Equal(fetched, library.Title(withCache)!.UpdatedAt);
        Assert.Equal(_titles.Get(legacy)!.FetchedAt, library.Title(legacy)!.UpdatedAt?.UtcDateTime);
    }

    [Fact]
    public async Task Title_ListsSeasonsEpisodesAndFiles()
    {
        var show = ShowTitle("Lost", 4607, 3, 2);
        var e2 = await Linked(@"Lost\Season 1\Lost.S01E02.mkv", show, (1, 2));
        var s2e1 = await Linked(@"Lost\Season 2\Lost.S02E01.mkv", show, (2, 1));
        await Linked(@"Lost\Lost.Unknown.mkv", show);
        Played(e2, 321, 2700, false, 10);
        Played(s2e1, 0, 2700, true, 11);

        var view = _library.Title(show)!;

        Assert.Equal("Lost", view.Name);
        Assert.Equal(4607, view.TmdbId);
        Assert.False(view.Offline);
        Assert.Equal([1, 2], view.Seasons.Select(s => s.Number));
        Assert.Equal("Season 1", view.Seasons[0].Name);
        Assert.Equal(LibraryIds.Season(show, 1), view.Seasons[0].Id);
        var season1 = view.Seasons[0].Episodes;
        Assert.Equal(3, season1.Count);
        Assert.Equal(e2, season1[1].FileId);
        Assert.Equal(321, season1[1].PositionS);
        Assert.False(season1[1].Watched);
        Assert.Null(season1[0].FileId);
        Assert.True(view.Seasons[1].Episodes[0].Watched);
        Assert.Equal("Lost.Unknown", Assert.Single(view.Files).Name);
        Assert.Null(_library.Title(987654));

        // A movie has no seasons and lists its file.
        var movie = MovieTitle("Heat", 949, 1995);
        var movieFile = await Linked(@"Heat (1995).mkv", movie);
        Played(movieFile, 100, 7000, false, 12);

        var movieView = _library.Title(movie)!;

        Assert.Empty(movieView.Seasons);
        var shown = Assert.Single(movieView.Files);
        Assert.Equal(movieFile, shown.FileId);
        Assert.Equal(100, shown.PositionS);
    }

    [Fact]
    public async Task Title_ListsUnwatchedRegularSeasonsWithNoFiles()
    {
        var show = ShowTitle("Brassic", 92621, 6, 6, 8, 8, 8, 7, 6);
        var first = await Linked("Brassic.S01E01.mkv", show, (1, 1));
        _titles.UpsertEpisodes(show, new SeasonDetails(0, [new EpisodeDetails(0, 1, "Special", 45, null)]));

        var seasons = _library.Title(show)!.Seasons;

        Assert.Equal([1, 2, 3, 4, 5, 6, 7], seasons.Select(s => s.Number));
        Assert.Equal([6, 6, 8, 8, 8, 7, 6], seasons.Select(s => s.Episodes.Count));
        Assert.Equal(first, seasons[0].Episodes[0].FileId);
        Assert.All(seasons.Skip(1).SelectMany(s => s.Episodes), episode =>
        {
            Assert.Null(episode.FileId);
            Assert.False(episode.Watched);
            Assert.False(episode.Missing);
        });
        Assert.Equal(first, _library.NextEpisodeFileId(show));
        var shared = _library.ForViewer(Viewer.Owner with { OverNetwork = true });
        Assert.Equal(1, Assert.Single(shared.Title(show)!.Seasons).Number);
    }

    [Fact]
    public async Task Title_GivesAMoviesLength_FromTheSourceElseItsPlayedFile()
    {
        var listed = _titles.Upsert(new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, 7.0, null, 170, [],
            Facts: new TitleFacts([], [], [], RuntimeMin: 170)));
        var heat = await Linked(@"Heat (1995).mkv", listed);
        Played(heat, 100, 7000, false, 12);

        var unlisted = MovieTitle("Klaus", 508439, 2019);
        var klaus = await Linked(@"Klaus (2019).mkv", unlisted);
        Played(klaus, 100, 5730, false, 12);

        var show = ShowTitle("Lost", 4607, 1);
        var episode = await Linked(@"Lost\Season 1\Lost.S01E01.mkv", show, (1, 1));
        Played(episode, 100, 2700, false, 12);

        Assert.Equal(170, _library.Title(listed)!.RuntimeMin);
        Assert.Equal(96, _library.Title(unlisted)!.RuntimeMin);
        Assert.Null(_library.Title(show)!.RuntimeMin);
    }

    // ---- Overrides ----

    [Fact]
    public async Task Rename_ChangesDisplayOnly_FileUntouched()
    {
        var movie = MovieTitle("Heat", 949, 1995);
        var file = await Linked(@"Heat (1995).mkv", movie);
        var path = _lib.PathOf(@"Heat (1995).mkv");
        var before = (File.ReadAllBytes(path), File.GetLastWriteTimeUtc(path), Directory.GetFiles(_lib.Root));

        _library.Rename(TargetKind.Title, movie, "  My Heat  ");

        Assert.Equal("My Heat", _library.Titles(TitleKind.Movie, TitleSort.Name, false).Single().Name);
        Assert.Equal("My Heat", _library.Title(movie)!.Name);
        Assert.Equal("Heat (1995).mkv", Row(@"Heat (1995).mkv").RelPath);
        Assert.Equal(before.Item1, File.ReadAllBytes(path));
        Assert.Equal(before.Item2, File.GetLastWriteTimeUtc(path));
        Assert.Equal(before.Item3, Directory.GetFiles(_lib.Root));
        Assert.Equal(file, Row(@"Heat (1995).mkv").Id);

        _library.Rename(TargetKind.Title, movie, null);
        Assert.Equal("Heat", _library.Title(movie)!.Name);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_overrides"));
    }

    [Fact]
    public async Task Rename_AppliesToSeasonEpisodeAndFile()
    {
        var show = ShowTitle("Lost", 4607, 2);
        await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        var loose = await Linked(@"Lost\Lost.Unknown.mkv", show);
        var episodeId = _library.Title(show)!.Seasons[0].Episodes[0].EpisodeId;

        _library.Rename(TargetKind.Season, LibraryIds.Season(show, 1), "The Island");
        _library.Rename(TargetKind.Episode, episodeId, "Pilot");
        _library.Rename(TargetKind.File, loose, "Cut footage");

        var view = _library.Title(show)!;
        Assert.Equal("The Island", view.Seasons[0].Name);
        Assert.Equal("Pilot", view.Seasons[0].Episodes[0].Name);
        Assert.Equal("Lost episode 2", view.Seasons[0].Episodes[1].Name);
        Assert.Equal("Cut footage", Assert.Single(view.Files).Name);
        Assert.Throws<ArgumentException>(() => _library.Rename(TargetKind.Folder, _folder.Id, "Nope"));
    }

    [Fact]
    public async Task Hide_ExcludesUntilIncludeHidden()
    {
        var keep = MovieTitle("Keep", 1);
        var hide = MovieTitle("Hide", 2);
        await Linked(@"keep.mkv", keep);
        await Linked(@"hide.mkv", hide);

        _library.SetHidden(TargetKind.Title, hide, true);

        Assert.Equal(["Keep"], _library.Titles(TitleKind.Movie, TitleSort.Name, false).Select(c => c.Name));
        var all = _library.Titles(TitleKind.Movie, TitleSort.Name, true);
        Assert.Equal(["Hide", "Keep"], all.Select(c => c.Name));
        Assert.True(all[0].Hidden);
        Assert.False(all[1].Hidden);
        Assert.Equal(["Keep"], _library.RecentlyAdded(10).Select(c => c.Name));
        Assert.Empty(_library.SearchLocal("hide", 10));
        Assert.True(_library.Title(hide)!.Hidden);

        _library.SetHidden(TargetKind.Title, hide, false);

        Assert.Equal(2, _library.Titles(TitleKind.Movie, TitleSort.Name, false).Count);
        Assert.Single(_library.SearchLocal("hide", 10));
    }

    // ---- More like this ----

    private async Task<int> MannMovie(string name, int tmdbId)
    {
        var id = _titles.Upsert(new TitleDetails(
            tmdbId, TitleKind.Movie, name, 1995, null, null, 7.0, $"/{tmdbId}.jpg", 100, [],
            Facts: new TitleFacts(["Crime"], [], [new PersonRef(1, "Michael Mann")])));
        await Linked($"{name}.mkv", id);
        return id;
    }

    [Fact]
    public async Task SimilarTo_ListsOnlyWhatTheLibraryLists()
    {
        var heat = await MannMovie("Heat", 1);
        var ali = await MannMovie("Ali", 2);
        var hidden = await MannMovie("Thief", 3);
        var archived = await MannMovie("Collateral", 4);
        await Linked("Up.mkv", MovieTitle("Up", 5));
        _library.SetHidden(TargetKind.Title, hidden, true);
        _library.MoveToArchive([archived]);
        _library.Rename(TargetKind.Title, ali, "Ali (2001)");

        var card = Assert.Single(_library.SimilarTo(heat, 20));

        Assert.Equal((ali, "Ali (2001)", "/2.jpg"), (card.TitleId, card.Name, card.PosterPath));
        // The page of a title in the Archive opens too, and the library has titles like it.
        Assert.Equal([heat, ali], _library.SimilarTo(archived, 20).Select(c => c.TitleId).Order());
        Assert.Empty(_library.SimilarTo(9999, 20));
    }

    [Fact]
    public async Task SimilarTo_KeepsTheirOrder_AndTheLimit()
    {
        var heat = await MannMovie("Heat", 1);
        var second = await MannMovie("Ali", 2);
        var first = await MannMovie("Thief", 3);
        Sql("UPDATE titles SET year = 1981 WHERE id = @second", new { second });

        Assert.Equal([first, second], _library.SimilarTo(heat, 20).Select(c => c.TitleId));
        Assert.Equal([first], _library.SimilarTo(heat, 1).Select(c => c.TitleId));
        Assert.Empty(_library.SimilarTo(heat, 0));
    }

    [Fact]
    public async Task HideFolder_HidesItsTitles()
    {
        var other = new TempLibrary();
        _extraLibs.Add(other);
        var folderB = _folders.Add(other.Root);
        other.File(@"OnlyB.2020.mkv", 4096);
        other.File(@"Mixed\Mixed.S01E02.mkv", 4096);
        _lib.File(@"OnlyA.2020.mkv", 4096);
        _lib.File(@"Mixed\Mixed.S01E01.mkv", 4096);
        await Scan();
        await _scanner.ScanAsync(folderB, Ct);

        var onlyA = MovieTitle("Only A", 1);
        var onlyB = MovieTitle("Only B", 2);
        var mixed = ShowTitle("Mixed", 3, 2);
        _matches.SetMatch(Row(@"OnlyA.2020.mkv").Id, onlyA, [], 1.0, "auto");
        _matches.SetMatch(_files.ByFolder(folderB.Id).Single(f => f.RelPath == "OnlyB.2020.mkv").Id, onlyB, [], 1.0, "auto");
        _matches.SetMatch(Row(@"Mixed\Mixed.S01E01.mkv").Id, mixed, _titles.EpisodeIds(mixed, [(1, 1)]), 1.0, "auto");
        _matches.SetMatch(
            _files.ByFolder(folderB.Id).Single(f => f.RelPath == @"Mixed\Mixed.S01E02.mkv").Id, mixed,
            _titles.EpisodeIds(mixed, [(1, 2)]), 1.0, "auto");

        _library.SetHidden(TargetKind.Folder, folderB.Id, true);

        Assert.Equal(["Mixed", "Only A"], _library.Titles(TitleKind.Movie, TitleSort.Name, false)
            .Concat(_library.Titles(TitleKind.Show, TitleSort.Name, false)).Select(c => c.Name).Order());
        var withHidden = _library.Titles(TitleKind.Movie, TitleSort.Name, true);
        Assert.True(withHidden.Single(c => c.Name == "Only B").Hidden);
        Assert.False(withHidden.Single(c => c.Name == "Only A").Hidden);
        Assert.True(_library.Folders().Single(f => f.Id == folderB.Id).Hidden);
        Assert.False(_library.Folders().Single(f => f.Id == _folder.Id).Hidden);

        _library.SetHidden(TargetKind.Folder, folderB.Id, false);
        Assert.Equal(2, _library.Titles(TitleKind.Movie, TitleSort.Name, false).Count);
    }

    // ---- Disabled folders ----

    // The app tells the library after it switches a folder (the search list is rebuilt on that).
    private void SetEnabled(int folderId, bool enabled)
    {
        _folders.SetEnabled(folderId, enabled);
        _library.NotifyChanged();
    }

    [Fact]
    public async Task DisabledFolder_LeavesTitlesRecentlyAddedAndSearch_AndComesBack()
    {
        var movie = MovieTitle("Heat", 1);
        var show = ShowTitle("Lost", 2, 2);
        await Linked("Heat.1995.mkv", movie);
        await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        Assert.Equal(2, _library.RecentlyAdded(10).Count);

        SetEnabled(_folder.Id, false);

        Assert.Empty(_library.Titles(TitleKind.Movie, TitleSort.Name, false));
        Assert.Empty(_library.Titles(TitleKind.Movie, TitleSort.Name, true)); // even with hidden items shown
        Assert.Empty(_library.Titles(TitleKind.Show, TitleSort.Name, true));
        Assert.Empty(_library.RecentlyAdded(10));
        Assert.Empty(_library.SearchLocal("heat", 10));
        Assert.Null(_library.Title(movie));

        SetEnabled(_folder.Id, true);

        Assert.Equal(["Heat"], _library.Titles(TitleKind.Movie, TitleSort.Name, false).Select(c => c.Name));
        Assert.Equal(2, _library.RecentlyAdded(10).Count);
        Assert.Single(_library.SearchLocal("heat", 10));
    }

    [Fact]
    public async Task DisabledFolder_LeavesContinueWatching_AndNextEpisode_KeepingProgress()
    {
        var show = ShowTitle("Lost", 2, 3);
        var e1 = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        await Linked(@"Lost\Lost.S01E02.mkv", show, (1, 2));
        Played(e1, 600, 2700, watched: false, hour: 10);
        Assert.Equal(e1, Assert.Single(_library.ContinueWatching(10)).FileId);
        Assert.Equal(e1, _library.NextEpisodeFileId(show));

        SetEnabled(_folder.Id, false);

        Assert.Empty(_library.ContinueWatching(10));
        Assert.Null(_library.NextEpisodeFileId(show));

        SetEnabled(_folder.Id, true);

        var back = Assert.Single(_library.ContinueWatching(10));
        Assert.Equal(e1, back.FileId);
        Assert.Equal(600, back.PositionS); // the progress was kept
        Assert.Equal(e1, _library.NextEpisodeFileId(show));
    }

    [Fact]
    public async Task DisabledFolder_LeavesNeedsReview_AndItsCount()
    {
        _lib.File(@"Other\Other.2020.mkv", 4096);
        _lib.File(@"Third\Third.2021.mkv", 4096);
        await Scan();
        foreach (var rel in new[] { @"Other\Other.2020.mkv", @"Third\Third.2021.mkv" })
            _matches.SetReview(Row(rel).Id, [], _titles.UpsertProvisional("X", TitleKind.Movie, null));
        Assert.Equal(2, _library.NeedsReviewCount());

        SetEnabled(_folder.Id, false);

        Assert.Equal(0, _library.NeedsReviewCount());
        Assert.Empty(_library.NeedsReview());

        SetEnabled(_folder.Id, true);

        Assert.Equal(2, _library.NeedsReviewCount());
        Assert.Equal(2, _library.NeedsReview().Count);
    }

    [Fact]
    public async Task DisabledFolder_StaysListed_WithItsFileCount_AndOnlyItsOwnFilesLeaveASharedTitle()
    {
        var other = new TempLibrary();
        _extraLibs.Add(other);
        var folderB = _folders.Add(other.Root);
        _lib.File(@"Mixed\Mixed.S01E01.mkv", 4096);
        other.File(@"Mixed\Mixed.S01E02.mkv", 4096);
        await Scan();
        await _scanner.ScanAsync(folderB, Ct);
        var mixed = ShowTitle("Mixed", 3, 2);
        _matches.SetMatch(Row(@"Mixed\Mixed.S01E01.mkv").Id, mixed, _titles.EpisodeIds(mixed, [(1, 1)]), 1.0, "auto");
        _matches.SetMatch(
            _files.ByFolder(folderB.Id).Single().Id, mixed, _titles.EpisodeIds(mixed, [(1, 2)]), 1.0, "auto");

        SetEnabled(folderB.Id, false);

        var row = _library.Folders().Single(f => f.Id == folderB.Id);
        Assert.False(row.Enabled);
        Assert.Equal(1, row.FileCount);
        Assert.Equal((1, 0), (row.ShowCount, row.MovieCount)); // a disabled folder still says what it holds
        var episodes = _library.Title(mixed)!.Seasons.SelectMany(s => s.Episodes).Where(e => e.FileId is not null).ToList();
        Assert.Single(episodes); // only the enabled folder's episode has a file
        Assert.Equal(["Mixed"], _library.Titles(TitleKind.Show, TitleSort.Name, false).Select(c => c.Name));
    }

    // ---- Matching ----

    [Fact]
    public async Task FixMatch_UpdatesAndAddsRule()
    {
        _lib.File(@"Mystery\Season 1\Mystery.S01E02.mkv", 4096);
        _lib.File(@"Mystery\Season 1\Mystery.S01E03.mkv", 4096);
        await Scan();
        var file = Row(@"Mystery\Season 1\Mystery.S01E02.mkv");
        Assert.Equal(MediaKind.Episode, file.Parsed.Kind);
        var provisional = _titles.UpsertProvisional("Mystery", TitleKind.Show, null);
        _matches.SetReview(file.Id, [new SearchCandidate(1, TitleKind.Show, "Wrong", null, 2001, 1, 5, null, null)], provisional);
        _tmdb.OnTitle(new TitleDetails(777, TitleKind.Show, "The Real Show", 2012, null, "Real.", 8.1, "/real.jpg", 40, [1]))
            .OnSeason(777, new SeasonDetails(1, [
                new EpisodeDetails(1, 1, "First", 40, null),
                new EpisodeDetails(1, 2, "Second", 40, null),
                new EpisodeDetails(1, 3, "Third", 40, null)]));
        var changedBefore = _changed;

        await _library.FixMatchAsync(file.Id, 777, TitleKind.Show, Ct);

        Assert.Equal("matched", Row(@"Mystery\Season 1\Mystery.S01E02.mkv").Status);
        Assert.Equal("user", Scalar<string>("SELECT source FROM file_titles WHERE file_id = @id", new { id = file.Id }));
        var real = _titles.ByTmdb(777, TitleKind.Show)!;
        Assert.Equal(real.Id, Scalar<int>("SELECT title_id FROM file_titles WHERE file_id = @id", new { id = file.Id }));
        Assert.Equal(
            "Second",
            Scalar<string>(
                "SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id", new { id = file.Id }));
        Assert.Equal(real.Id, _matches.FindRule(_folder.Id, "Mystery", "Mystery"));
        Assert.Null(_library.Title(provisional));
        Assert.Equal("The Real Show", _library.Title(real.Id)!.Name);
        Assert.Empty(_library.NeedsReview());
        Assert.True(_changed > changedBefore);
    }

    [Theory]
    [InlineData(@"Mystery\")]
    [InlineData("")]
    public async Task FolderMatch_ProposesNamelessEpisodes_AndStoresOnlyWhatWasConfirmed(string folder)
    {
        string[] rels = [folder + "s01,e01.mkv", folder + "s01,e02.mkv", folder + "s01,e09.mkv"];
        foreach (var rel in rels) _lib.File(rel, 4096);
        await Scan();
        foreach (var rel in rels) _matches.SetReview(Row(rel).Id, [], _titles.UpsertProvisional("Mystery", TitleKind.Show, null));
        _tmdb.OnTitle(new TitleDetails(777, TitleKind.Show, "The Real Show", 2012, null, "Real.", 8.1, "/real.jpg", 40, [1]))
            .OnSeason(777, new SeasonDetails(1, [new EpisodeDetails(1, 1, "First", 40, null), new EpisodeDetails(1, 2, "Second", 40, null)]));

        var proposal = await _library.ProposeFolderMatchAsync(Row(rels[0]).Id, 777, Ct);

        Assert.Equal([Row(rels[0]).Id, Row(rels[1]).Id], proposal.Matches.Select(m => m.FileId));
        Assert.Equal("S01E02 · Second", proposal.Matches[1].Label);
        Assert.Equal("TMDB has no S01E09", Assert.Single(proposal.Skipped).Reason);
        Assert.All(rels, rel => Assert.Equal("review", Row(rel).Status));

        var matched = await _library.ApplyFolderMatchAsync(proposal, Ct);
        Assert.Equal([Row(rels[0]).Id, Row(rels[1]).Id], matched);

        Assert.Equal("matched", Row(rels[0]).Status);
        Assert.Equal("matched", Row(rels[1]).Status);
        Assert.NotEqual("matched", Row(rels[2]).Status);

        // Undo: the picks are taken back and the files wait for identification again, with no rule left behind.
        Assert.Equal(matched.Order(), _library.ForgetFileMatches(matched).Order());
        Assert.Equal("pending", Row(rels[0]).Status);
        Assert.Equal("pending", Row(rels[1]).Status);
        Assert.Equal("auto", Scalar<string>("SELECT source FROM file_titles WHERE file_id = @id", new { id = Row(rels[0]).Id }));
        Assert.Equal(0, Scalar<long>("SELECT COUNT(*) FROM match_rules"));
    }

    [Fact]
    public async Task FolderMatch_LeavesOutFilesNamedForAnotherShow_InTheSameShowFolder()
    {
        string[] rels = [@"TV\Lost\Lost.S01E01.mkv", @"TV\Lost\lost.s01e02.720p.mkv", @"TV\Dark\Dark.S01E02.mkv", @"TV\Lost\S01E03.mkv"];
        foreach (var rel in rels) _lib.File(rel, 4096);
        await Scan();
        foreach (var rel in rels) _matches.SetReview(Row(rel).Id, [], _titles.UpsertProvisional("Lost", TitleKind.Show, null));
        _tmdb.OnTitle(new TitleDetails(777, TitleKind.Show, "Lost", 2004, null, "Island.", 8.1, "/lost.jpg", 40, [1]))
            .OnSeason(777, new SeasonDetails(1, [
                new EpisodeDetails(1, 1, "Pilot", 40, null),
                new EpisodeDetails(1, 2, "Pilot 2", 40, null),
                new EpisodeDetails(1, 3, "Tabula Rasa", 40, null)]));

        var proposal = await _library.ProposeFolderMatchAsync(Row(rels[0]).Id, 777, Ct);

        var listed = proposal.Matches.Select(m => m.FileId).Concat(proposal.Skipped.Select(s => s.FileId)).ToList();
        Assert.DoesNotContain(Row(@"TV\Dark\Dark.S01E02.mkv").Id, listed);
        Assert.Contains(Row(@"TV\Lost\lost.s01e02.720p.mkv").Id, listed);
    }

    [Fact]
    public async Task FixFileMatch_MovesTheFileAlone_WithNoRuleForItsShowFolder()
    {
        _lib.File(@"Mystery\Season 1\Mystery.S01E02.mkv", 4096);
        _lib.File(@"Mystery\Season 1\Mystery.S01E03.mkv", 4096);
        await Scan();
        var file = Row(@"Mystery\Season 1\Mystery.S01E02.mkv");
        var sibling = Row(@"Mystery\Season 1\Mystery.S01E03.mkv");
        var provisional = _titles.UpsertProvisional("Mystery", TitleKind.Show, null);
        SearchCandidate[] wrong = [new(1, TitleKind.Show, "Wrong", null, 2001, 1, 5, null, null)];
        _matches.SetReview(file.Id, wrong, provisional);
        _matches.SetReview(sibling.Id, wrong, provisional);
        _tmdb.OnTitle(new TitleDetails(777, TitleKind.Show, "The Real Show", 2012, null, "Real.", 8.1, "/real.jpg", 40, [1]))
            .OnSeason(777, new SeasonDetails(1, [new EpisodeDetails(1, 1, "First", 40, null), new EpisodeDetails(1, 2, "Second", 40, null)]));

        await _library.FixFileMatchAsync(file.Id, 777, TitleKind.Show, Ct);

        var real = _titles.ByTmdb(777, TitleKind.Show)!;
        Assert.Equal(real.Id, Scalar<int>("SELECT title_id FROM file_titles WHERE file_id = @id", new { id = file.Id }));
        Assert.Equal("user", Scalar<string>("SELECT source FROM file_titles WHERE file_id = @id", new { id = file.Id }));
        Assert.Null(_matches.FindRule(_folder.Id, "Mystery", "Mystery"));
        Assert.Equal("review", Row(@"Mystery\Season 1\Mystery.S01E03.mkv").Status);
    }

    [Fact]
    public async Task FixMatch_RuleReachesReviewSiblings_OnTheNextIdentificationRun()
    {
        var rels = new[]
        {
            @"Mystery\Season 1\Mystery.S01E01.mkv", @"Mystery\Season 1\Mystery.S01E02.mkv", @"Mystery\Season 1\Mystery.S01E03.mkv",
        };
        foreach (var rel in rels) _lib.File(rel, 4096);
        _lib.File(@"Other\Season 1\Mystery.S01E01.mkv", 4096);
        _lib.File(@"Mystery\Mystery (2001).mkv", 4096);
        await Scan();
        var guesses = new[] { new SearchCandidate(1, TitleKind.Show, "Wrong", null, 2001, 1, 5, null, null) };
        foreach (var rel in rels.Append(@"Other\Season 1\Mystery.S01E01.mkv").Append(@"Mystery\Mystery (2001).mkv"))
            _matches.SetReview(Row(rel).Id, guesses, _titles.UpsertProvisional("Mystery", TitleKind.Show, null));
        _tmdb.OnTitle(new TitleDetails(777, TitleKind.Show, "The Real Show", 2012, null, "Real.", 8.1, "/real.jpg", 40, [1]))
            .OnSeason(777, new SeasonDetails(1, [
                new EpisodeDetails(1, 1, "First", 40, null),
                new EpisodeDetails(1, 2, "Second", 40, null),
                new EpisodeDetails(1, 3, "Third", 40, null)]));

        await _library.FixMatchAsync(Row(rels[0]).Id, 777, TitleKind.Show, Ct);

        Assert.Equal("matched", Row(rels[0]).Status);
        Assert.Equal("pending", Row(rels[1]).Status);
        Assert.Equal("pending", Row(rels[2]).Status);
        // Another show folder, and a loose file with the same title, are not covered by the rule.
        Assert.Equal("review", Row(@"Other\Season 1\Mystery.S01E01.mkv").Status);
        Assert.Equal("review", Row(@"Mystery\Mystery (2001).mkv").Status);

        _tmdb.Searches.Clear();
        _tmdb.TitleFetches.Clear();
        _tmdb.SeasonFetches.Clear();
        var settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        settings.Save(new AppSettings { TmdbKey = "key" });
        var hub = new ActivityHub(_clock);
        using var connectivity = new Connectivity(_ => Task.FromResult(true), _clock, hub);
        using var identification = new IdentificationService(_db, _tmdb, new NoProbe(), connectivity, settings, hub, _clock);
        await identification.RunPendingAsync(Ct);

        var realId = _titles.ByTmdb(777, TitleKind.Show)!.Id;
        foreach (var (rel, name) in new[] { (rels[1], "Second"), (rels[2], "Third") })
        {
            var id = Row(rel).Id;
            Assert.Equal("matched", Row(rel).Status);
            Assert.Equal("rule", Scalar<string>("SELECT source FROM file_titles WHERE file_id = @id", new { id }));
            Assert.Equal(realId, Scalar<int>("SELECT title_id FROM file_titles WHERE file_id = @id", new { id }));
            Assert.Equal(
                name,
                Scalar<string>(
                    "SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id", new { id }));
        }

        // The rule answered for them: TMDB was never searched for the show.
        Assert.Empty(_tmdb.Searches);
        Assert.Equal(3, _library.Title(realId)!.Seasons.Single().Episodes.Count(e => e.FileId is not null));
    }

    [Fact]
    public async Task ForgetMatch_SearchesAgain_AndFindsTheShow()
    {
        var rels = new List<string>
        {
            @"Mystery\Season 1\Mystery.S01E01.mkv", @"Mystery\Season 1\Mystery.S01E02.mkv",
            @"Mystery\Season 1\Mystery.S01E02.1080p.mkv", // a second copy of an episode
        };
        foreach (var rel in rels) _lib.File(rel, 4096);
        await Scan();
        TeachTwoShows();
        await Identify();
        var right = _titles.ByTmdb(615, TitleKind.Show)!.Id;
        _library.NotifyChanged();
        Assert.False(_library.Title(right)!.PickedByHand);

        foreach (var rel in rels) await _library.FixMatchAsync(Row(rel).Id, 777, TitleKind.Show, Ct);
        rels.Add(@"Mystery\Season 1\Mystery.S01E03.mkv"); // arrives later, so the pick's folder rule places it
        _lib.File(rels[^1], 4096);
        await Scan();
        await Identify();
        _library.NotifyChanged();
        var wrong = _titles.ByTmdb(777, TitleKind.Show)!.Id;
        Assert.Equal("rule", Source(rels[^1]));
        Assert.True(_library.Title(wrong)!.PickedByHand);
        var changedBefore = _changed;

        var queued = _library.ForgetMatch(wrong);

        Assert.Equal(rels.Select(r => Row(r).Id).Order(), queued.Order());
        Assert.All(rels, rel => Assert.Equal("pending", Row(rel).Status));
        Assert.Null(_matches.FindRule(_folder.Id, "Mystery", "Mystery"));
        Assert.True(_changed > changedBefore);

        await Identify();
        _library.NotifyChanged();

        Assert.All(rels, rel =>
        {
            Assert.Equal("matched", Row(rel).Status);
            Assert.Equal("auto", Source(rel));
            Assert.Equal(right, _library.TitleOfFile(Row(rel).Id));
        });
        Assert.False(_library.Title(right)!.PickedByHand);
        Assert.Null(_library.Title(wrong));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LeaveUnmatched_PreservesTheKnownShowWithoutAnEpisode(bool byRule)
    {
        const string rel = @"Mystery\Mystery.S01E99.mkv";
        _lib.File(rel, 4096);
        await Scan();
        TeachTwoShows();
        var show = ShowTitle("Mystery", 615, 3);
        if (byRule) _matches.AddRule(_folder.Id, "Mystery", "Mystery", show);
        await Identify();
        _library.NotifyChanged();

        var item = Assert.Single(_library.NeedsReview());
        Assert.Equal("Mystery", item.KnownShow);
        Assert.Equal(show, item.ReviewTitleId);
        Assert.Equal([item.FileId], _library.LeaveUnmatched(item.FileId));
        await Scan();
        await Identify();
        _library.NotifyChanged();
        Assert.Empty(_library.NeedsReview());
        Assert.Equal(show, _library.TitleOfFile(item.FileId));
        Assert.Single(_library.Title(show)!.Files);
        Assert.Equal("user", Source(rel));
    }

    [Fact]
    public async Task KeepSeparate_AndKeepUnderShow_DoNotGuessAnEpisode()
    {
        const string rel = @"Mystery\Mystery.S01E01.mkv";
        _lib.File(rel, 4096);
        await Scan();
        var file = Row(rel).Id;
        var show = ShowTitle("Mystery", 615, 3);
        _matches.SetReview(file, [], show);
        Assert.Equal([file], _library.LeaveUnmatched(file, separate: true));
        Assert.NotEqual(show, _library.TitleOfFile(file));
        await _library.KeepUnderShowAsync(file, 615, Ct);
        Assert.Equal(show, _library.TitleOfFile(file));
        Assert.Single(_library.Title(show)!.Files);
        Assert.Null(_matches.FindRule(_folder.Id, "Mystery", "Mystery"));
    }

    [Fact]
    public async Task LeaveUnmatched_KeepsAMovieInTheLibrary_OffReview_ThroughRescans()
    {
        const string rel = "Family Holiday.mkv";
        _lib.File(rel, 4096);
        await Scan();
        await Identify();
        _library.NotifyChanged();
        var file = Row(rel).Id;
        Assert.Equal("review", Row(rel).Status);

        Assert.Equal([file], _library.LeaveUnmatched(file));

        Assert.Empty(_library.NeedsReview());
        var card = Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, false));
        Assert.Equal("Family Holiday", card.Name);
        Assert.True(card is { Offline: true, LeftUnmatched: true });
        Assert.Empty(_library.RecentlyAdded(10));

        Sql("UPDATE files SET status = 'pending' WHERE id = @file", new { file }); // what a rescan does to a file that changed
        var asked = _tmdb.Searches.Count;
        await Identify();
        _library.NotifyChanged();

        Assert.Equal("matched", Row(rel).Status);
        Assert.Equal(asked, _tmdb.Searches.Count);
        Assert.Empty(_library.NeedsReview());
        Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, false));
    }

    [Fact]
    public async Task LeaveUnmatched_OnlyIncludesConfirmedReviewFilesOnTheSameShow_AndFixMatchBringsItBack()
    {
        var rels = new List<string> { @"Mystery\Season 1\Mystery.S01E01.mkv", @"Mystery\Season 1\Mystery.S01E02.mkv", @"Other\Other.S01E01.mkv" };
        foreach (var rel in rels) _lib.File(rel, 4096);
        await Scan();
        await Identify();
        _library.NotifyChanged();
        Assert.All(rels, rel => Assert.Equal("review", Row(rel).Status));

        var first = Row(rels[0]).Id;
        var second = Row(rels[1]).Id;
        Assert.Equal([first], _library.LeaveUnmatched(first));
        Assert.Equal("review", Row(rels[1]).Status);
        var show = _library.TitleOfFile(first);
        Assert.Null(_matches.FindRule(_folder.Id, "Mystery", "Mystery"));
        Assert.Equal(show, _library.NeedsReview().Single(r => r.FileId == second).ReviewTitleId);

        // Older versions saved this rule when leaving a show unmatched.
        _matches.AddRule(_folder.Id, "Mystery", "Mystery", show!.Value);
        rels.Add(@"Mystery\Season 1\Mystery.S01E03.mkv");
        _lib.File(rels[^1], 4096);
        await Scan();
        await Identify();
        _library.NotifyChanged();

        var third = Row(rels[3]).Id;
        Assert.Equal("review", Row(rels[3]).Status);
        Assert.Equal([second, third], _library.LeaveUnmatched(second, [first, third, Row(rels[2]).Id]));
        Assert.Equal([Row(rels[2]).Id], _library.NeedsReview().Select(r => r.FileId));

        TeachTwoShows();
        foreach (var rel in (string[])[rels[0], rels[1], rels[3]]) await _library.FixMatchAsync(Row(rel).Id, 777, TitleKind.Show, Ct);

        var real = _titles.ByTmdb(777, TitleKind.Show)!.Id;
        Assert.Equal(real, _library.TitleOfFile(Row(rels[3]).Id));
        Assert.Equal(real, _matches.FindRule(_folder.Id, "Mystery", "Mystery"));
        Assert.Null(_library.Title(show!.Value));
    }

    [Fact]
    public async Task ForgetMatch_AfterLeaveUnmatched_IdentifiesTheFilesAgain()
    {
        const string rel = @"Mystery\Season 1\Mystery.S01E01.mkv";
        _lib.File(rel, 4096);
        await Scan();
        await Identify();
        _library.NotifyChanged();
        _library.LeaveUnmatched(Row(rel).Id);

        Assert.Equal([Row(rel).Id], _library.ForgetMatch(_library.TitleOfFile(Row(rel).Id)!.Value));
        TeachTwoShows();
        await Identify();
        _library.NotifyChanged();

        Assert.Equal(_titles.ByTmdb(615, TitleKind.Show)!.Id, _library.TitleOfFile(Row(rel).Id));
    }

    [Fact]
    public async Task ForgetMatch_Offline_KeepsTheFilesOnTheTitle()
    {
        const string rel = @"Mystery\Season 1\Mystery.S01E01.mkv";
        _lib.File(rel, 4096);
        await Scan();
        TeachTwoShows();
        await _library.FixMatchAsync(Row(rel).Id, 777, TitleKind.Show, Ct);
        var wrong = _titles.ByTmdb(777, TitleKind.Show)!.Id;

        _library.ForgetMatch(wrong);
        await Identify(online: false);

        Assert.Equal("pending", Row(rel).Status);
        Assert.Equal(wrong, _library.TitleOfFile(Row(rel).Id));
    }

    [Fact]
    public void ForgetMatch_UnknownTitle_QueuesNothing()
    {
        Assert.Empty(_library.ForgetMatch(12345));
        Assert.Null(_library.TitleOfFile(12345));
    }

    private void TeachTwoShows()
    {
        _tmdb.OnSearch("Mystery", null, TitleKind.Show, new SearchCandidate(615, TitleKind.Show, "Mystery", null, 2012, 50, 8, null, null));
        foreach (var (id, name) in new[] { (615, "Mystery"), (777, "Wrong") })
        {
            _tmdb.OnTitle(new TitleDetails(id, TitleKind.Show, name, 2012, null, null, 8, null, 40, [1]))
                .OnSeason(id, new SeasonDetails(1, [
                    new EpisodeDetails(1, 1, "First", 40, null),
                    new EpisodeDetails(1, 2, "Second", 40, null),
                    new EpisodeDetails(1, 3, "Third", 40, null)]));
        }
    }

    private string Source(string rel) =>
        Scalar<string>("SELECT source FROM file_titles WHERE file_id = @id", new { id = Row(rel).Id });

    private async Task Identify(bool online = true)
    {
        var settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        settings.Save(new AppSettings { TmdbKey = "key" });
        var hub = new ActivityHub(_clock);
        using var connectivity = new Connectivity(_ => Task.FromResult(online), _clock, hub);
        if (!online) connectivity.ReportOffline();
        using var identification = new IdentificationService(_db, _tmdb, new NoProbe(), connectivity, settings, hub, _clock);
        await identification.RunPendingAsync(Ct);
    }

    private sealed class NoProbe : IFileProbe
    {
        public Task<FileProbe?> ProbeAsync(string path, CancellationToken ct) => Task.FromResult<FileProbe?>(null);

        public Task<byte[]?> ReadCoverAsync(string path, int stream, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    }

    [Fact]
    public async Task FixMatch_Movie_AddsNoRule()
    {
        _lib.File(@"Pack\Season 1\Pack.S01E01.mkv", 4096);
        await Scan();
        var file = Row(@"Pack\Season 1\Pack.S01E01.mkv");
        _tmdb.OnTitle(new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, 8, null, 170, []));

        await _library.FixMatchAsync(file.Id, 949, TitleKind.Movie, Ct);

        Assert.Null(_matches.FindRule(_folder.Id, "Pack", "Pack"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_episodes"));
        Assert.Equal("Heat", Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, false)).Name);
    }

    [Theory]
    [InlineData(UnavailableReason.Offline)]
    [InlineData(UnavailableReason.NoKey)]
    [InlineData(UnavailableReason.KeyRejected)]
    public async Task FixMatch_WhenTmdbCannotAnswer_ThrowsAndStoresNothing(UnavailableReason reason)
    {
        _lib.File(@"Mystery\Mystery.S01E01.mkv", 4096);
        await Scan();
        var file = Row(@"Mystery\Mystery.S01E01.mkv");
        var provisional = _titles.UpsertProvisional("Mystery", TitleKind.Show, null);
        _matches.SetProvisional(file.Id, provisional);
        _tmdb.Unavailable = reason;
        var titlesBefore = Scalar<int>("SELECT COUNT(*) FROM titles");

        var error = await Assert.ThrowsAsync<MetadataUnavailableException>(
            () => _library.FixMatchAsync(file.Id, 777, TitleKind.Show, Ct));

        Assert.Equal(reason, error.Reason);
        Assert.Equal("offline", Row(@"Mystery\Mystery.S01E01.mkv").Status);
        Assert.Equal(provisional, Scalar<int>("SELECT title_id FROM file_titles WHERE file_id = @id", new { id = file.Id }));
        Assert.Equal(titlesBefore, Scalar<int>("SELECT COUNT(*) FROM titles"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM match_rules"));
    }

    // TMDB answers for the show and then stops: an outage says nothing about which episodes there are.
    [Theory]
    [InlineData(4, null)]
    [InlineData(5, null)]
    [InlineData(null, UnavailableReason.ServerError)]
    [InlineData(null, UnavailableReason.RateLimited)]
    public async Task FixMatch_WhenTmdbStopsAnsweringAboutTheEpisodes_ThrowsAndStoresNothing(int? failingSeason, UnavailableReason? failingOrders)
    {
        const string rel = @"Futurama\Season 04\S04E13 Bend Her.mkv";
        _lib.File(rel, 4096);
        await Scan();
        _tmdb.OnTitle(new TitleDetails(615, TitleKind.Show, "Futurama", 1999, null, null, 8.4, null, 22, [4, 5]))
            .OnSeason(615, new SeasonDetails(4, [new EpisodeDetails(4, 1, "Roswell That Ends Well", 22, null)]))
            .OnSeason(615, new SeasonDetails(5, [new EpisodeDetails(5, 1, "Crimes of the Hot", 22, null)]));
        if (failingSeason is { } season) _tmdb.FailingSeasons.Add((615, season));
        _tmdb.NumberingUnavailable = failingOrders;

        await Assert.ThrowsAsync<MetadataUnavailableException>(() => _library.FixMatchAsync(Row(rel).Id, 615, TitleKind.Show, Ct));

        Assert.Equal("pending", Row(rel).Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles"));
    }

    [Fact]
    public async Task FixMatch_ASeasonTmdbDoesNotHave_MatchesTheShowWithoutEpisodes()
    {
        const string rel = @"Futurama\Season 09\S09E01.mkv";
        _lib.File(rel, 4096);
        await Scan();
        _tmdb.OnTitle(new TitleDetails(615, TitleKind.Show, "Futurama", 1999, null, null, 8.4, null, 22, [4]))
            .OnSeason(615, new SeasonDetails(4, [new EpisodeDetails(4, 1, "Roswell That Ends Well", 22, null)]));

        await _library.FixMatchAsync(Row(rel).Id, 615, TitleKind.Show, Ct);

        Assert.Equal("matched", Row(rel).Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_episodes"));
    }

    [Theory]
    [InlineData(@"Futurama\Season 04\S04E01 Kif Gets Knocked Up a Notch.mkv", "5x2 Kif Gets Knocked Up a Notch")]
    [InlineData(@"Futurama\Season 04\S04E13 Bend Her.mkv", "5x3 Bend Her")]
    [InlineData(@"Futurama\Season 04\S04E02 A Tale of Two Santas.mkv", "4x2 A Tale of Two Santas")]
    public async Task FixMatch_FindsEpisodesByTitle_LikeTheRulePath(string rel, string expected)
    {
        _lib.File(rel, 4096);
        await Scan();
        var file = Row(rel);
        _tmdb.OnTitle(new TitleDetails(615, TitleKind.Show, "Futurama", 1999, null, null, 8.4, null, 22, [1, 4, 5]))
            .OnSeason(615, new SeasonDetails(1, [new EpisodeDetails(1, 1, "Space Pilot 3000", 22, null)]))
            .OnSeason(615, new SeasonDetails(4, [
                new EpisodeDetails(4, 1, "Roswell That Ends Well", 22, null),
                new EpisodeDetails(4, 2, "A Tale of Two Santas", 22, null)]))
            .OnSeason(615, new SeasonDetails(5, [
                new EpisodeDetails(5, 1, "Crimes of the Hot", 22, null),
                new EpisodeDetails(5, 2, "Kif Gets Knocked Up a Notch", 22, null),
                new EpisodeDetails(5, 3, "Bend Her", 22, null)]));

        await _library.FixMatchAsync(file.Id, 615, TitleKind.Show, Ct);

        Assert.Equal(expected, Scalar<string>(
            "SELECT e.season || 'x' || e.number || ' ' || e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id",
            new { id = file.Id }));
    }

    [Fact]
    public async Task FixMatch_TitleNamingNoEpisode_LinksTheShowWithoutTheEpisodeAtItsNumber()
    {
        const string rel = @"Futurama\Season 04\S04E01 Not An Episode Anywhere.mkv";
        _lib.File(rel, 4096);
        await Scan();
        var file = Row(rel);
        _tmdb.OnTitle(new TitleDetails(615, TitleKind.Show, "Futurama", 1999, null, null, 8.4, null, 22, [4, 5]))
            .OnSeason(615, new SeasonDetails(4, [new EpisodeDetails(4, 1, "Roswell That Ends Well", 22, null)]))
            .OnSeason(615, new SeasonDetails(5, [new EpisodeDetails(5, 1, "Crimes of the Hot", 22, null)]));

        await _library.FixMatchAsync(file.Id, 615, TitleKind.Show, Ct);

        Assert.Equal("matched", Row(rel).Status);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM file_titles WHERE file_id = @id", new { id = file.Id }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_episodes WHERE file_id = @id", new { id = file.Id }));
    }

    [Fact]
    public async Task FixMatch_UnknownFile_Throws()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _library.FixMatchAsync(12345, 1, TitleKind.Show, Ct));
    }

    [Fact]
    public async Task NotMedia_RemovesFromTitles()
    {
        var film = MovieTitle("Real Film", 1);
        await Linked(@"film.mkv", film);
        _lib.File(@"Extras\bonus.mkv", 4096);
        await Scan();
        var bonus = Row(@"Extras\bonus.mkv");
        var provisional = _titles.UpsertProvisional("bonus", TitleKind.Movie, null);
        _matches.SetProvisional(bonus.Id, provisional);
        Assert.Equal(2, _library.Titles(TitleKind.Movie, TitleSort.Name, false).Count);

        _library.SetAside([bonus.Id], other: false);

        Assert.Equal(["Real Film"], _library.Titles(TitleKind.Movie, TitleSort.Name, false).Select(c => c.Name));
        Assert.Equal("not_media", Row(@"Extras\bonus.mkv").Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE id = @provisional", new { provisional }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_titles WHERE file_id = @id", new { id = bonus.Id }));
        Assert.Empty(_library.NeedsReview());
    }

    [Fact]
    public async Task NotMedia_KeepsTheShowWhileItHasOtherFiles()
    {
        var show = ShowTitle("Lost", 4607, 2);
        await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        var extra = await Linked(@"Lost\Lost.S01E02.mkv", show, (1, 2));

        _library.SetAside([extra], other: false);

        Assert.Equal(["Lost"], _library.Titles(TitleKind.Show, TitleSort.Name, false).Select(c => c.Name));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM file_titles WHERE title_id = @show", new { show }));
    }

    [Fact]
    public async Task ProvisionalTitles_AppearWithOfflineFlag()
    {
        _lib.File(@"Strange Film 2019.mkv", 4096);
        await Scan();
        var file = Row(@"Strange Film 2019.mkv");
        _matches.SetProvisional(file.Id, _titles.UpsertProvisional("Strange Film", TitleKind.Movie, 2019));
        await Linked(@"Heat (1995).mkv", MovieTitle("Heat", 949, 1995));

        var cards = _library.Titles(TitleKind.Movie, TitleSort.Name, false);

        var strange = cards.Single(c => c.Name == "Strange Film");
        Assert.True(strange.Offline);
        Assert.Null(strange.PosterPath);
        Assert.Equal(2019, strange.Year);
        Assert.False(cards.Single(c => c.Name == "Heat").Offline);
        Assert.True(_library.Title(strange.TitleId)!.Offline);
        Assert.Contains(_library.RecentlyAdded(10), c => c.Offline);
    }

    // It is on Needs review. A file still waiting to be looked up is nowhere else, so that one stays on the shelf.
    [Fact]
    public async Task RecentlyAdded_LeavesOutWhatNeedsReview()
    {
        await Linked(@"Heat (1995).mkv", MovieTitle("Heat", 949, 1995));
        _lib.File(@"Mystery E08.mkv", 4096);
        await Scan();
        var file = Row(@"Mystery E08.mkv");
        _matches.SetReview(file.Id, [], _titles.UpsertProvisional("Mystery E08", TitleKind.Movie, null));
        _library.NotifyChanged();

        Assert.Equal(["Heat"], _library.RecentlyAdded(10).Select(c => c.Name));
        Assert.Single(_library.NeedsReview());

        _matches.SetMatch(file.Id, MovieTitle("Mystery", 950), [], 1.0, "user");
        _library.NotifyChanged();

        Assert.Equal(["Heat", "Mystery"], _library.RecentlyAdded(10).Select(c => c.Name).Order());
    }

    [Fact]
    public async Task FileThatNeedsReview_IsInNoList_UntilItIsReviewed()
    {
        await Linked(@"Heat (1995).mkv", MovieTitle("Heat", 949, 1995));
        _lib.File(@"Birthday.mkv", 4096);
        await Scan();
        var file = Row(@"Birthday.mkv").Id;
        var title = _titles.UpsertProvisional("Birthday", TitleKind.Movie, null);
        _matches.SetProvisional(file, title); // before it is looked up it has a card
        Played(file, 300, 2700, false, 10);
        _library.NotifyChanged();
        Assert.Equal(["Birthday", "Heat"], MovieNames());

        _matches.SetReview(file, [], title);
        _library.NotifyChanged();

        Assert.Equal(["Heat"], MovieNames());
        Assert.Null(_library.Title(title));
        Assert.Empty(_library.SearchLocal("Birthday", 10));
        Assert.Empty(_library.ContinueWatching(10));
        var folder = Assert.Single(_library.Folders());
        Assert.Equal((1, 1, 1), (folder.FileCount, folder.MovieCount, folder.WaitingCount));

        _library.LeaveUnmatched(file);

        Assert.Equal(["Birthday", "Heat"], MovieNames());
        Assert.Equal(300, Assert.Single(_library.ContinueWatching(10)).PositionS);
        Assert.Equal(0, Assert.Single(_library.Folders()).WaitingCount);

        string[] MovieNames() => [.. _library.Titles(TitleKind.Movie, TitleSort.Name, true).Select(c => c.Name)];
    }

    [Fact]
    public async Task EpisodeThatNeedsReview_IsNotOnItsShowsPage_ButNeedsReviewNamesTheShow()
    {
        var show = ShowTitle("Lost", 4607, 2);
        _lib.File(@"Lost\Lost pilot cut.mkv", 4096);
        await Scan();
        var waiting = Row(@"Lost\Lost pilot cut.mkv").Id;
        _matches.SetReview(waiting, [], show);
        _library.NotifyChanged();

        Assert.Null(_library.Title(show));
        Assert.Equal("Lost", Assert.Single(_library.NeedsReview()).KnownShow);

        await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));

        Assert.Empty(_library.Title(show)!.Files);
        Assert.Single(_library.PreviewDelete(show).Files);
    }

    // Needs review doesn't ask about a hidden file, so it has to stay where it can be shown again.
    [Fact]
    public async Task HiddenFileThatNeedsReview_StaysAmongTheHiddenTitles()
    {
        _lib.File(@"Birthday.mkv", 4096);
        await Scan();
        var file = Row(@"Birthday.mkv").Id;
        _matches.SetReview(file, [], _titles.UpsertProvisional("Birthday", TitleKind.Movie, null));

        _library.SetHidden(TargetKind.File, file, true);

        Assert.Empty(_library.NeedsReview());
        Assert.Empty(_library.Titles(TitleKind.Movie, TitleSort.Name, false));
        Assert.True(Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, true)).Hidden);
    }

    [Fact]
    public async Task MissingFile_ShowsMissing_KeepsProgress()
    {
        var show = ShowTitle("Lost", 4607, 2);
        var e1 = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        Played(e1, 300, 2700, false, 10);
        _lib.Delete(@"Lost\Lost.S01E01.mkv");
        await Scan();

        var episode = _library.Title(show)!.Seasons[0].Episodes[0];

        Assert.True(episode.Missing);
        Assert.Equal(e1, episode.FileId);
        Assert.Equal(300, episode.PositionS);
        Assert.True(Assert.Single(_library.Titles(TitleKind.Show, TitleSort.Name, false)).Missing);
        var item = Assert.Single(_library.ContinueWatching(10));
        Assert.True(item.Missing);
        Assert.Equal(300, item.PositionS);
        Assert.Null(_library.NextEpisodeFileId(show));
    }

    [Fact]
    public async Task NeedsReview_ListsReviewFilesWithCandidates()
    {
        _lib.File(@"Fargo Season 1\Fargo.S01E01.mkv", 4096);
        _lib.File(@"Other\Other.2020.mkv", 4096);
        await Scan();
        var fargo = Row(@"Fargo Season 1\Fargo.S01E01.mkv");
        var other = Row(@"Other\Other.2020.mkv");
        _matches.SetReview(fargo.Id, [
            new SearchCandidate(60622, TitleKind.Show, "Fargo", null, 2014, 9, 8.9, null, null),
            new SearchCandidate(275, TitleKind.Movie, "Fargo", null, 1996, 8, 8.1, null, null)],
            _titles.UpsertProvisional("Fargo", TitleKind.Show, null));
        _matches.SetReview(other.Id, [], _titles.UpsertProvisional("Other", TitleKind.Movie, 2020));

        var items = _library.NeedsReview();

        Assert.Equal(2, items.Count);
        var item = items.Single(i => i.FileId == fargo.Id);
        Assert.Equal("Fargo.S01E01.mkv", item.FileName);
        Assert.Equal("Fargo", item.ParsedTitle);
        Assert.Equal(MediaKind.Episode, item.Kind);
        Assert.Equal(@"Fargo Season 1", item.ShowFolder);
        Assert.Null(items.Single(i => i.FileId == other.Id).ShowFolder);
        Assert.Equal([60622, 275], item.Candidates.Select(c => c.TmdbId));
        Assert.Equal(TitleKind.Movie, item.Candidates[1].Kind);
        Assert.Empty(items.Single(i => i.FileId == other.Id).Candidates);

        _library.SetHidden(TargetKind.File, other.Id, true);
        Assert.Equal([fargo.Id], _library.NeedsReview().Select(i => i.FileId));
    }

    [Fact]
    public async Task NeedsReviewCount_MatchesNeedsReview_SkippingHiddenFilesAndFolders()
    {
        _lib.File(@"Fargo Season 1\Fargo.S01E01.mkv", 4096);
        _lib.File(@"Other\Other.2020.mkv", 4096);
        _lib.File(@"Third\Third.2021.mkv", 4096);
        await Scan();
        Assert.Equal(0, _library.NeedsReviewCount());
        foreach (var rel in new[] { @"Fargo Season 1\Fargo.S01E01.mkv", @"Other\Other.2020.mkv", @"Third\Third.2021.mkv" })
            _matches.SetReview(Row(rel).Id, [], _titles.UpsertProvisional("X", TitleKind.Movie, null));

        Assert.Equal(3, _library.NeedsReviewCount());

        _library.SetHidden(TargetKind.File, Row(@"Other\Other.2020.mkv").Id, true);
        Assert.Equal(2, _library.NeedsReviewCount());
        Assert.Equal(_library.NeedsReview().Count, _library.NeedsReviewCount());

        _library.SetHidden(TargetKind.Folder, _folder.Id, true);
        Assert.Equal(0, _library.NeedsReviewCount());
        Assert.Empty(_library.NeedsReview());
    }

    [Fact]
    public async Task NeedsReview_SkipsMissingFiles_AndListsThemAgainWhenRestored()
    {
        _lib.File(@"Movies\Keep.2001.mkv", 4096);
        var gone = _lib.File(@"Movies\Gone.2001.mkv", 4096);
        await Scan();
        var keepRow = Row(@"Movies\Keep.2001.mkv");
        var goneRow = Row(@"Movies\Gone.2001.mkv");
        _matches.SetReview(keepRow.Id, [], _titles.UpsertProvisional("Keep", TitleKind.Movie, 2001));
        _matches.SetReview(goneRow.Id, [], _titles.UpsertProvisional("Gone", TitleKind.Movie, 2001));

        Assert.Equal(2, _library.NeedsReviewCount());
        Assert.Equal(2, _library.NeedsReview().Count);

        File.Delete(gone);
        await Scan();

        Assert.Equal(1, _library.NeedsReviewCount());
        Assert.Equal([keepRow.Id], _library.NeedsReview().Select(i => i.FileId));

        _lib.File(@"Movies\Gone.2001.mkv", 4096);
        await Scan();

        Assert.Equal(2, _library.NeedsReviewCount());
        Assert.Equal(2, _library.NeedsReview().Count);
    }

    [Fact]
    public async Task MarkMissingReviewFiles_MarksDeletedReviewFilesWithoutRescanning()
    {
        _lib.File(@"Movies\Keep.2001.mkv", 4096);
        var gone = _lib.File(@"Movies\Gone.2001.mkv", 4096);
        await Scan();
        var keepRow = Row(@"Movies\Keep.2001.mkv");
        var goneRow = Row(@"Movies\Gone.2001.mkv");
        _matches.SetReview(keepRow.Id, [], _titles.UpsertProvisional("Keep", TitleKind.Movie, 2001));
        _matches.SetReview(goneRow.Id, [], _titles.UpsertProvisional("Gone", TitleKind.Movie, 2001));

        var changes = 0;
        _library.Changed += () => changes++;

        Assert.Equal(0, _library.MarkMissingReviewFiles());
        Assert.Equal(0, changes);

        File.Delete(gone);

        Assert.Equal(1, _library.MarkMissingReviewFiles());
        Assert.Equal(1, changes);
        Assert.Equal(1, _library.NeedsReviewCount());
        Assert.Equal([keepRow.Id], _library.NeedsReview().Select(i => i.FileId));
        Assert.True(_files.Get(goneRow.Id)!.Missing);
    }

    // ---- Folders ----

    [Fact]
    public async Task Folders_IncludeIgnoredFoldersAndUnavailable()
    {
        _lib.File(@"Movie.2020.mkv", 4096);
        _lib.File(@"GTA IV\setup.bin", 4096);
        var result = await Scan();
        var gone = _folders.Add(Path.Combine(_dir, "not-connected"));
        _library.RecordScan(_folder.Id, result);

        var rows = _library.Folders();

        var live = rows.Single(f => f.Id == _folder.Id);
        Assert.Equal(_lib.Root, live.Path);
        Assert.Equal(["GTA IV"], live.IgnoredFolders);
        Assert.Equal(1, live.FileCount);
        Assert.False(live.Unavailable);
        Assert.True(live.Enabled);
        Assert.True(rows.Single(f => f.Id == gone.Id).Unavailable);
        Assert.Empty(rows.Single(f => f.Id == gone.Id).IgnoredFolders);
    }

    // ---- Watched and next episode ----

    [Fact]
    public async Task ShowWatched_CardActionCanBeUndoneWithoutChangingEpisodeProgress()
    {
        var show = ShowTitle("Severance", 123, 3);
        var first = await Linked("Severance.S01E01.mkv", show, (1, 1));
        var second = await Linked("Severance.S01E02.mkv", show, (1, 2));
        await Linked("Severance.S01E03.mkv", show, (1, 3));
        Played(first, 2400, 2700, true, 10);
        Played(second, 600, 2700, false, 11);
        var progress = new ProgressStore(_db);
        var before = new[] { progress.Get(LibraryDatabase.OwnerId, first), progress.Get(LibraryDatabase.OwnerId, second) };

        _library.MarkWatched([show], [], true);

        Assert.True(Assert.Single(_library.Titles(TitleKind.Show, TitleSort.Name, false)).Watched);
        Assert.Empty(_library.ContinueWatching(10));
        Assert.Equal(before, new[] { progress.Get(LibraryDatabase.OwnerId, first), progress.Get(LibraryDatabase.OwnerId, second) });

        _library.MarkWatched([show], [], false);

        Assert.False(Assert.Single(_library.Titles(TitleKind.Show, TitleSort.Name, false)).Watched);
        var resume = Assert.Single(_library.ContinueWatching(10));
        Assert.Equal(second, resume.FileId);
        Assert.Equal(600, resume.PositionS);
        Assert.Equal(before, new[] { progress.Get(LibraryDatabase.OwnerId, first), progress.Get(LibraryDatabase.OwnerId, second) });
    }

    [Fact]
    public async Task SetWatched_MarksTheEpisode_AndUnwatchedKeepsAMidwayPosition()
    {
        var show = ShowTitle("Lost", 4607, 2);
        var e1 = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        Played(e1, 900, 2700, false, 10);
        var changedBefore = _changed;

        _library.SetWatched(e1, true);

        Assert.True(_library.Title(show)!.Seasons[0].Episodes[0].Watched);
        Assert.Equal(changedBefore + 1, _changed);

        _library.SetWatched(e1, false);

        var episode = _library.Title(show)!.Seasons[0].Episodes[0];
        Assert.False(episode.Watched);
        Assert.Equal(900, episode.PositionS);
        Assert.Equal(e1, Assert.Single(_library.ContinueWatching(10)).FileId); // it resumes where it was
        Assert.Equal(changedBefore + 2, _changed);
    }

    [Fact]
    public async Task SetWatched_UnwatchedOrReset_OnAFileNeverPlayed_ShowsNoProgress()
    {
        var movie = MovieTitle("Heat", 949);
        var unwatched = await Linked("Heat.mkv", movie);
        var reset = await Linked("Heat.Extended.mkv", movie);
        var untouched = await Linked("Heat.Remastered.mkv", movie);

        _library.SetWatched(unwatched, false);
        _library.ResetProgress(reset);

        var snapshot = LibrarySnapshot.Load(_db, Viewer.Owner);
        Assert.All(snapshot.Files.Where(f => f.Id == unwatched || f.Id == reset || f.Id == untouched), f => Assert.Null(f.Progress));
        Assert.Empty(_library.ContinueWatching(10));
    }

    [Fact]
    public async Task SetWatched_Unwatched_StartsAFinishedFileOver()
    {
        var movie = MovieTitle("Heat", 949);
        var file = await Linked("Heat.mkv", movie);
        Played(file, 9800, 10200, true, 10);

        _library.SetWatched(file, false);

        var view = Assert.Single(_library.Title(movie)!.Files);
        Assert.Equal((false, 0), (view.Watched, view.PositionS));
        Assert.Empty(_library.ContinueWatching(10));
    }

    [Fact]
    public async Task ResetProgress_ForgetsTheWatchedFlagAndThePosition()
    {
        var show = ShowTitle("Lost", 4607, 2);
        var e1 = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        var e2 = await Linked(@"Lost\Lost.S01E02.mkv", show, (1, 2));
        Played(e1, 900, 2700, true, 10);
        Played(e2, 600, 2700, false, 11);
        var changedBefore = _changed;

        _library.ResetProgress(e1);
        _library.ResetProgress(e2);

        var episodes = _library.Title(show)!.Seasons[0].Episodes;
        Assert.Equal([(false, 0.0), (false, 0.0)], episodes.Select(e => (e.Watched, e.PositionS)));
        Assert.Empty(_library.ContinueWatching(10));
        Assert.Equal(changedBefore + 2, _changed);
        Assert.Throws<ArgumentException>(() => _library.ResetProgress(99999));
    }

    [Fact]
    public async Task SetShowWatched_CountsTheShowAsWatched_AndItsPageKeepsEachEpisodesOwnState()
    {
        var show = ShowTitle("Severance", 123, 3);
        var first = await Linked("Severance.S01E01.mkv", show, (1, 1));
        var second = await Linked("Severance.S01E02.mkv", show, (1, 2));
        await Linked("Severance.S01E03.mkv", show, (1, 3));
        Played(first, 2400, 2700, true, 10);
        Played(second, 600, 2700, false, 11);
        var changedBefore = _changed;

        _library.SetShowWatched(show, true);

        var card = Assert.Single(_library.Titles(TitleKind.Show, TitleSort.Name, false));
        Assert.True(card.Watched);
        Assert.Equal((true, true, false), (card.State!.ShowMarkedWatched, card.State.AnyWatched, card.State.AllWatched));
        Assert.True(Assert.Single(_library.SearchLocal("severance", 5)).Watched);
        var page = _library.Title(show)!;
        Assert.True(page.ShowMarkedWatched);
        Assert.Equal(
            [(true, 2400.0), (false, 600.0), (false, 0.0)], page.Seasons[0].Episodes.Select(e => (e.Watched, e.PositionS)));
        Assert.Equal(second, _library.NextEpisodeFileId(show)); // Play still goes to where the episodes say
        Assert.Equal(changedBefore + 1, _changed);

        _library.SetShowWatched(show, true); // already marked
        Assert.Equal(changedBefore + 1, _changed);
    }

    [Fact]
    public async Task SetShowWatched_LeavesContinueWatching_UntilSomethingIsPlayedAfterTheMark()
    {
        var show = ShowTitle("Severance", 123, 3);
        var first = await Linked("Severance.S01E01.mkv", show, (1, 1));
        var second = await Linked("Severance.S01E02.mkv", show, (1, 2));
        Played(first, 2400, 2700, true, 10);
        Played(second, 600, 2700, false, 11);
        Assert.Equal(second, Assert.Single(_library.ContinueWatching(10)).FileId);

        _library.SetShowWatched(show, true);

        Assert.Empty(_library.ContinueWatching(10));

        // Played an hour after the mark was set.
        _clock.Advance(TimeSpan.FromHours(1));
        new ProgressStore(_db, _clock).Save(LibraryDatabase.OwnerId, second, 900, 2700);

        var resume = Assert.Single(_library.ContinueWatching(10));
        Assert.Equal((second, 900.0), (resume.FileId, resume.PositionS));
        Assert.True(resume.State!.ShowMarkedWatched);
        Assert.True(Assert.Single(_library.Titles(TitleKind.Show, TitleSort.Name, false)).Watched); // the mark itself stays
    }

    [Fact]
    public async Task SetShowWatched_IsForShowsTheLibraryHolds()
    {
        var movie = MovieTitle("Heat", 949);
        await Linked("Heat.mkv", movie);
        var changedBefore = _changed;

        Assert.Throws<ArgumentException>(() => _library.SetShowWatched(movie, true));
        Assert.Throws<ArgumentException>(() => _library.SetShowWatched(99999, true));
        Assert.Throws<ArgumentException>(() => _library.SetShowEpisodesWatched(movie, true));

        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_watched"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM progress"));
        Assert.Equal(changedBefore, _changed);
    }

    [Fact]
    public async Task SetShowEpisodesWatched_MarksEveryFile_AndLeavesTheShowsOwnMarkAlone()
    {
        var show = ShowTitle("Severance", 123, 3);
        var first = await Linked("Severance.S01E01.mkv", show, (1, 1));
        var second = await Linked("Severance.S01E02.mkv", show, (1, 2));
        await Linked("Severance.S01E03.mkv", show, (1, 3));
        Played(first, 2600, 2700, true, 10);
        Played(second, 600, 2700, false, 11);
        var changedBefore = _changed;

        _library.SetShowEpisodesWatched(show, true);

        var page = _library.Title(show)!;
        Assert.All(page.Seasons[0].Episodes, e => Assert.True(e.Watched));
        Assert.False(page.ShowMarkedWatched);
        Assert.Equal(changedBefore + 1, _changed);

        _library.SetShowEpisodesWatched(show, true); // nothing left to mark
        Assert.Equal(changedBefore + 1, _changed);

        _library.SetShowWatched(show, true);
        _library.SetShowEpisodesWatched(show, false);

        // The finished file starts over. The one left half-way keeps its place.
        page = _library.Title(show)!;
        Assert.Equal(
            [(false, 0.0), (false, 600.0), (false, 0.0)], page.Seasons[0].Episodes.Select(e => (e.Watched, e.PositionS)));
        Assert.True(page.ShowMarkedWatched);
    }

    [Fact]
    public async Task NextEpisodeFileId_ResumesThenAdvances()
    {
        var show = ShowTitle("Lost", 4607, 3);
        var e1 = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        var e2 = await Linked(@"Lost\Lost.S01E02.mkv", show, (1, 2));
        var e3 = await Linked(@"Lost\Lost.S01E03.mkv", show, (1, 3));

        Assert.Equal(e1, _library.NextEpisodeFileId(show));

        Played(e1, 0, 2000, true, 9);
        Assert.Equal(e2, _library.NextEpisodeFileId(show));

        Played(e2, 700, 2000, false, 10);
        Assert.Equal(e2, _library.NextEpisodeFileId(show));

        Played(e2, 0, 2000, true, 10);
        Played(e3, 0, 2000, true, 11);
        Assert.Equal(e1, _library.NextEpisodeFileId(show));
    }

    [Fact]
    public async Task NextEpisodeFileId_MovieAndEmptyTitle()
    {
        var movie = MovieTitle("Heat", 949);
        var file = await Linked(@"Heat.mkv", movie);

        Assert.Equal(file, _library.NextEpisodeFileId(movie));
        Assert.Null(_library.NextEpisodeFileId(424242));
    }

    // ---- Search ----

    [Fact]
    public async Task SearchLocal_FuzzyAndInstant()
    {
        await Linked(@"saul.mkv", MovieTitle("Better Call Saul", 60059));
        await Linked(@"The Sopranos.mkv", MovieTitle("The Sopranos", 1398));
        await Linked(@"Klaus.mkv", MovieTitle("Klaus", 508439));
        SeedManyTitles(5000);

        // Warm-up: builds the in-memory title list.
        _library.SearchLocal("warm", 20);

        var breaking = _library.SearchLocal("breaking", 20);
        var saul = _library.SearchLocal("saul", 20);
        var typo = _library.SearchLocal("bettr call sul", 20);

        Assert.Empty(breaking);
        Assert.Equal("Better Call Saul", Assert.Single(saul).Name);
        Assert.Equal("Better Call Saul", Assert.Single(typo).Name);
        Assert.Equal(5003, _library.Titles(TitleKind.Movie, TitleSort.Name, false).Count);
    }

    [Fact]
    public async Task SearchLocal_TypoWithoutTheSequelNumber_FindsEverySequel()
    {
        await Linked(@"a.mkv", MovieTitle("Open Season", 7484));
        await Linked(@"b.mkv", MovieTitle("Open Season 2", 13690));

        var found = _library.SearchLocal("opne season", 10).Select(c => c.Name).Order();

        Assert.Equal(["Open Season", "Open Season 2"], found);
    }

    [Fact]
    public async Task SearchLocal_MatchesTokensPrefixesAndOrderAndLimit()
    {
        await Linked(@"a.mkv", MovieTitle("The Sopranos", 1));
        await Linked(@"b.mkv", MovieTitle("Spider-Man: Across the Spider-Verse", 2));
        await Linked(@"c.mkv", MovieTitle("Spider-Man", 3));
        await Linked(@"d.mkv", MovieTitle("Cloudy with a Chance of Meatballs", 4));

        Assert.Equal(["The Sopranos"], _library.SearchLocal("sopranos", 10).Select(c => c.Name));
        Assert.Equal(["The Sopranos"], _library.SearchLocal("the sop", 10).Select(c => c.Name));
        Assert.Equal(["Spider-Man", "Spider-Man: Across the Spider-Verse"], _library.SearchLocal("spider man", 10).Select(c => c.Name));
        Assert.Equal(["Cloudy with a Chance of Meatballs"], _library.SearchLocal("meatball chance", 10).Select(c => c.Name));
        Assert.Single(_library.SearchLocal("spider", 1));
        Assert.Empty(_library.SearchLocal("   ", 10));
        Assert.Empty(_library.SearchLocal("breaking", 10));
    }

    [Fact]
    public async Task SearchLocal_SeesRenamesAndOutsideChanges()
    {
        var movie = MovieTitle("Heat", 949);
        await Linked(@"heat.mkv", movie);
        Assert.Single(_library.SearchLocal("heat", 10));
        Assert.Empty(_library.SearchLocal("ice cream", 10));

        // The new name is found. The TMDB name still is, for a user who remembers the old one.
        _library.Rename(TargetKind.Title, movie, "Ice Cream");
        Assert.Equal("Ice Cream", Assert.Single(_library.SearchLocal("ice cream", 10)).Name);
        Assert.Equal("Ice Cream", Assert.Single(_library.SearchLocal("heat", 10)).Name);

        // A scan or identification run changed the data behind the library's back.
        var other = MovieTitle("Collateral", 1);
        await Linked(@"collateral.mkv", other);
        Assert.Empty(_library.SearchLocal("collateral", 10));
        var raised = 0;
        _library.Changed += () => raised++;
        _library.NotifyChanged();
        Assert.Equal(1, raised);
        Assert.Single(_library.SearchLocal("collateral", 10));
    }

    private void SeedManyTitles(int count)
    {
        string[] first = ["Quiet", "Golden", "Hidden", "Broken", "Crimson", "Silent", "Distant", "Frozen", "Hollow", "Velvet"];
        string[] second = ["River", "Harbor", "Garden", "Empire", "Winter", "Signal", "Island", "Tower", "Canyon", "Orchard"];
        string[] third = ["Rising", "Letters", "Hours", "Tales", "Season", "Dreams", "Stories", "Echoes", "Roads", "Gates"];
        var json = "{\"Kind\":\"Movie\",\"Title\":\"x\",\"Year\":null,\"Season\":null,\"Episodes\":[],\"EpisodeTitles\":[],\"ShowFolder\":null,\"TmdbId\":null,\"ImdbId\":null}";

        using var conn = _db.Open();
        using var transaction = conn.BeginTransaction();
        for (var i = 0; i < count; i++)
        {
            var name = $"{first[i % 10]} {second[i / 10 % 10]} {third[i / 100 % 10]} {i / 1000}";
            var titleId = conn.ExecuteScalar<long>(
                "INSERT INTO titles(tmdb_id, kind, name, year, poster_path) VALUES (@tmdb, 'movie', @name, 2000, '/x.jpg') RETURNING id",
                new { tmdb = 100_000 + i, name }, transaction);
            var fileId = conn.ExecuteScalar<long>(
                """
                INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status)
                VALUES (@folder, @rel, 1000, 0, @seen, 0, @json, 'matched') RETURNING id
                """,
                new { folder = _folder.Id, rel = $"bulk\\{i}.mkv", seen = Utc(1), json }, transaction);
            conn.Execute(
                "INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@fileId, @titleId, 1.0, 'auto')",
                new { fileId, titleId }, transaction);
        }

        transaction.Commit();
    }

    // ---- Delete ----

    [Fact]
    public async Task PreviewDelete_ListsFiles()
    {
        var show = ShowTitle("Lost", 4607, 2);
        _lib.File(@"Lost\Lost.S01E01.mkv", 1000);
        _lib.File(@"Lost\Lost.S01E02.mkv", 2500);
        _lib.File(@"Lost\Lost.S01E03.mkv", 700);
        await Scan();
        var e1 = Row(@"Lost\Lost.S01E01.mkv");
        var e2 = Row(@"Lost\Lost.S01E02.mkv");
        var e3 = Row(@"Lost\Lost.S01E03.mkv");
        _matches.SetMatch(e1.Id, show, [], 1.0, "auto");
        _matches.SetMatch(e2.Id, show, [], 1.0, "auto");
        _matches.SetMatch(e3.Id, show, [], 1.0, "auto");
        _lib.Delete(@"Lost\Lost.S01E03.mkv");
        await Scan();

        var preview = _library.PreviewDelete(show);

        Assert.Equal("Lost", preview.TitleName);
        Assert.Equal(show, preview.TitleId);
        Assert.Equal([_lib.PathOf(@"Lost\Lost.S01E01.mkv"), _lib.PathOf(@"Lost\Lost.S01E02.mkv")], preview.Files.Select(f => f.Path));
        Assert.Equal(3500, preview.TotalSize);
        Assert.Empty(_recycled);
        Assert.Empty(_library.PreviewDelete(31337).Files);
    }

    [Fact]
    public async Task DeleteFromDisk_UsesRecycleBin()
    {
        var show = ShowTitle("Lost", 4607, 2);
        var e1 = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        var e2 = await Linked(@"Lost\Lost.S01E02.mkv", show, (1, 2));
        Played(e1, 300, 2700, false, 10);
        var preview = _library.PreviewDelete(show);
        var changedBefore = _changed;

        var result = await _library.DeleteFromDiskAsync(preview);

        var expected = new[] { _lib.PathOf(@"Lost\Lost.S01E01.mkv"), _lib.PathOf(@"Lost\Lost.S01E02.mkv") };
        Assert.Equal(expected, _recycled.Order());
        Assert.Equal(expected, result.Deleted.Order());
        Assert.Empty(result.Failed);
        // The injected action does not delete, so the files are still there: only the library let go of them.
        Assert.True(File.Exists(expected[0]));
        Assert.Empty(_library.Titles(TitleKind.Show, TitleSort.Name, includeHidden: true));
        Assert.False(_library.Title(show)!.Archive!.CanReturn);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM files WHERE id IN (@e1, @e2)", new { e1, e2 }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM progress"));
        Assert.True(_changed > changedBefore);
    }

    [Fact]
    public async Task DeleteFromDisk_FailedFileStaysInLibrary()
    {
        var movie = MovieTitle("Heat", 949);
        var good = await Linked(@"good.mkv", movie);
        var locked = await Linked(@"locked.mkv", movie);
        var library = new LocalLibrary(
            _db, _tmdb, path => path.EndsWith("locked.mkv") ? throw new IOException("In use.") : RecycleResult.Recycled, _clock);

        var result = await library.DeleteFromDiskAsync(library.PreviewDelete(movie));

        Assert.Equal([_lib.PathOf("good.mkv")], result.Deleted);
        var failure = Assert.Single(result.Failed);
        Assert.Equal(_lib.PathOf("locked.mkv"), failure.Path);
        Assert.Contains("In use", failure.Reason);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM files WHERE id = @good", new { good }));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM files WHERE id = @locked", new { locked }));
        Assert.NotNull(library.Title(movie));
    }

    [Fact]
    public async Task DeleteFromDisk_DeclinedFile_StaysInLibraryAndIsReported()
    {
        var movie = MovieTitle("Heat", 949);
        var small = await Linked(@"small.mkv", movie);
        var huge = await Linked(@"huge.mkv", movie);
        Played(huge, 100, 7000, false, 10);
        // Windows would delete this one for good (too big for the bin) and the answer to its question was no.
        var library = new LocalLibrary(
            _db, _tmdb, path => path.EndsWith("huge.mkv") ? RecycleResult.Declined : RecycleResult.Recycled, _clock);

        var result = await library.DeleteFromDiskAsync(library.PreviewDelete(movie));

        Assert.Equal([_lib.PathOf("small.mkv")], result.Deleted);
        var failure = Assert.Single(result.Failed);
        Assert.True(failure.Declined);
        Assert.Equal(_lib.PathOf("huge.mkv"), failure.Path);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM files WHERE id = @small", new { small }));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM files WHERE id = @huge", new { huge }));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @huge", new { huge }));
        Assert.NotNull(library.Title(movie));
    }

    [Fact]
    public async Task DeleteFromDisk_FailedOutcome_StaysInLibraryWithTheReason()
    {
        var movie = MovieTitle("Heat", 949);
        var file = await Linked(@"heat.mkv", movie);
        var library = new LocalLibrary(
            _db, _tmdb, _ => new RecycleResult(RecycleOutcome.Failed, "Windows could not move it."), _clock);

        var result = await library.DeleteFromDiskAsync(library.PreviewDelete(movie));

        Assert.Empty(result.Deleted);
        var failure = Assert.Single(result.Failed);
        Assert.False(failure.Declined);
        Assert.Equal("Windows could not move it.", failure.Reason);
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM files WHERE id = @file", new { file }));
    }

    [Fact]
    public async Task PreviewDelete_FlagsFilesNotOnAFixedDrive()
    {
        var movie = MovieTitle("Heat", 949);
        await Linked(@"heat.mkv", movie);

        var local = _library.PreviewDelete(movie);
        Assert.False(Assert.Single(local.Files).MayDeletePermanently);

        _driveType = DriveType.Network;
        var network = _library.PreviewDelete(movie);
        Assert.True(Assert.Single(network.Files).MayDeletePermanently);

        _driveType = DriveType.Removable;
        Assert.True(Assert.Single(_library.PreviewDelete(movie).Files).MayDeletePermanently);
    }

    [Fact]
    public async Task DeleteFromDisk_NeverTouchesAFileOutsideTheLibraryFolders()
    {
        var movie = MovieTitle("Heat", 949);
        var inside = await Linked(@"inside.mkv", movie);
        var outsidePath = Path.Combine(Path.GetDirectoryName(_lib.Root)!, "outside.mkv");
        File.WriteAllText(outsidePath, "not part of the library");
        var escaping = await Linked(@"escape.mkv", movie);
        Sql("UPDATE files SET rel_path = @rel WHERE id = @escaping", new { rel = @"..\outside.mkv", escaping });

        var preview = _library.PreviewDelete(movie);
        Assert.Equal([inside], preview.Files.Select(f => f.FileId));

        // A hand-made preview that names the escaping file is refused as well.
        var forged = new DeletePreview(movie, "Heat", [new DeleteFile(escaping, outsidePath, 1), new DeleteFile(99999, outsidePath, 1)]);
        var result = await _library.DeleteFromDiskAsync(forged);

        Assert.Empty(_recycled);
        Assert.Empty(result.Deleted);
        Assert.Equal(2, result.Failed.Count);
        Assert.True(File.Exists(outsidePath));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM files WHERE id = @escaping", new { escaping }));
    }

    [Fact]
    public async Task DeleteFromDisk_RefusesAFileThatChangedOrMovedSincePreview()
    {
        var movie = MovieTitle("Heat", 949);
        var changed = await Linked(@"heat.mkv", movie);
        var moved = await Linked(@"heat-extra.mkv", movie);
        var preview = _library.PreviewDelete(movie);

        // Replace the first file with different content and size, and relink the second to a new path.
        File.WriteAllBytes(Path.Combine(_lib.Root, "heat.mkv"), new byte[9000]);
        File.Move(Path.Combine(_lib.Root, "heat-extra.mkv"), Path.Combine(_lib.Root, "heat-moved.mkv"));
        Sql("UPDATE files SET rel_path = 'heat-moved.mkv' WHERE id = @moved", new { moved });

        var result = await _library.DeleteFromDiskAsync(preview);

        Assert.Empty(_recycled);
        Assert.Empty(result.Deleted);
        Assert.Equal(2, result.Failed.Count);
        Assert.Contains(result.Failed, f => f.Reason.Contains("changed", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Failed, f => f.Reason.Contains("moved", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM files WHERE id IN (@changed, @moved)", new { changed, moved }));
    }

    // ---- No writes into library folders ----

    [Fact]
    public async Task NoMethodWritesIntoLibraryFolder()
    {
        var show = ShowTitle("Lost", 4607, 2);
        var e1 = await Linked(@"Lost\Lost.S01E01.mkv", show, (1, 1));
        await Linked(@"Lost\Lost.S01E02.mkv", show, (1, 2));
        var movie = MovieTitle("Heat", 949, 1995);
        await Linked(@"Heat (1995).mkv", movie);
        _lib.File(@"Mystery\Mystery.S01E01.mkv", 4096);
        _lib.File(@"Junk\junk.mkv", 4096);
        await Scan();
        var mystery = Row(@"Mystery\Mystery.S01E01.mkv");
        var junk = Row(@"Junk\junk.mkv");
        _matches.SetReview(mystery.Id, [], _titles.UpsertProvisional("Mystery", TitleKind.Show, null));
        _matches.SetProvisional(junk.Id, _titles.UpsertProvisional("junk", TitleKind.Movie, null));
        _tmdb.OnTitle(new TitleDetails(777, TitleKind.Show, "Real", 2012, null, null, 8, null, 40, [1]))
            .OnSeason(777, new SeasonDetails(1, [new EpisodeDetails(1, 1, "First", 40, null)]));
        var before = Snapshot(_lib.Root);

        _ = _library.ContinueWatching(10);
        _ = _library.RecentlyAdded(10);
        _ = _library.Titles(TitleKind.Show, TitleSort.Name, true);
        _ = _library.Title(show);
        _ = _library.NeedsReview();
        _ = _library.Folders();
        _ = _library.SearchLocal("lost", 10);
        _ = _library.NextEpisodeFileId(show);
        _library.Rename(TargetKind.Title, show, "Renamed");
        _library.Rename(TargetKind.Season, LibraryIds.Season(show, 1), "Season Renamed");
        _library.Rename(TargetKind.Episode, _library.Title(show)!.Seasons[0].Episodes[0].EpisodeId, "Pilot");
        _library.Rename(TargetKind.File, e1, "Named file");
        _library.SetHidden(TargetKind.Title, movie, true);
        _library.SetHidden(TargetKind.Season, LibraryIds.Season(show, 1), true);
        _library.SetHidden(TargetKind.Episode, _library.Title(show)!.Seasons[0].Episodes[1].EpisodeId, true);
        _library.SetHidden(TargetKind.File, e1, true);
        _library.SetHidden(TargetKind.Folder, _folder.Id, true);
        _library.SetWatched(e1, true);
        _library.SetWatched(e1, false);
        await _library.FixMatchAsync(mystery.Id, 777, TitleKind.Show, Ct);
        _library.ForgetMatch(_library.TitleOfFile(mystery.Id)!.Value);
        _library.SetAside([junk.Id], other: false);
        _ = _library.PreviewDelete(show);
        _library.NotifyChanged();

        Assert.Equal(before, Snapshot(_lib.Root));
        Assert.Empty(_recycled);
    }

    private static List<string> Snapshot(string root) =>
        Directory.EnumerateFileSystemEntries(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal)
            .Select(p =>
            {
                var info = new FileInfo(p);
                var isDirectory = info.Attributes.HasFlag(FileAttributes.Directory);
                return $"{Path.GetRelativePath(root, p)}|{info.Attributes}|{info.LastWriteTimeUtc.Ticks}|{(isDirectory ? 0 : info.Length)}";
            })
            .ToList();

    // ---- Changed event ----

    [Fact]
    public async Task Changed_FiresAfterEveryEdit()
    {
        var movie = MovieTitle("Heat", 949);
        var file = await Linked(@"heat.mkv", movie);
        _tmdb.OnTitle(new TitleDetails(950, TitleKind.Movie, "Heat 2", 2030, null, null, 5, null, 100, []));
        var start = _changed;

        _library.Rename(TargetKind.Title, movie, "A");
        _library.SetHidden(TargetKind.Title, movie, true);
        _library.SetWatched(file, true);
        await _library.FixMatchAsync(file, 950, TitleKind.Movie, Ct);
        _library.SetAside([file], other: false);

        Assert.Equal(start + 5, _changed);
    }

    [Fact]
    public async Task ShowCards_FallBackToCachedEpisodeCount_WhenFactsOmitIt()
    {
        var show = _titles.Upsert(new TitleDetails(501, TitleKind.Show, "Older Show", 2020, null, null, 8.0, null, 45, [1]));
        _titles.UpsertEpisodes(show, new SeasonDetails(0, [new EpisodeDetails(0, 1, "Special", 45, null)]));
        _titles.UpsertEpisodes(show, new SeasonDetails(1, [
            new EpisodeDetails(1, 1, "One", 45, null),
            new EpisodeDetails(1, 2, "Two", 45, null),
            new EpisodeDetails(1, 3, "Three", 45, null),
        ]));
        var file = await Linked(@"Older\S01E01.mkv", show);
        Played(file, 300, 2700, false, 9);

        var card = Assert.Single(_library.RecentlyAdded(10));
        var resume = Assert.Single(_library.ContinueWatching(10));

        Assert.Equal(3, card.Facts?.EpisodeCount);
        Assert.Equal(3, resume.EpisodeCount);
    }
}
