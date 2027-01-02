using System.Globalization;
using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Probing;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Identification;

public sealed class IdentificationServiceTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-idsvc-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly StubProbe _probe = new();
    private readonly LibraryDatabase _db;
    private readonly ActivityHub _hub;
    private readonly FileStore _files;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly LibraryScanner _scanner;
    private readonly SettingsStore _settings;
    private readonly Connectivity _connectivity;
    private readonly IdentificationService _service;
    private readonly LibraryFolder _folder;
    private volatile bool _networkUp = true;

    public IdentificationServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _hub = new ActivityHub(_clock);
        _files = new FileStore(_db);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _scanner = new LibraryScanner(_db, _hub, _clock);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _settings.Save(new AppSettings { TmdbKey = "first-key" });
        _connectivity = new Connectivity(
            async ct =>
            {
                await Task.Delay(1, ct);
                return _networkUp;
            },
            _clock,
            _hub);
        _service = new IdentificationService(_db, _tmdb, _probe, _connectivity, _settings, _hub, _clock);
        _folder = new FolderStore(_db, _clock).Add(_lib.Root);
    }

    public void Dispose()
    {
        _service.Dispose();
        _connectivity.Dispose();
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SearchCandidate ShowHit(int id, string name, int? year) =>
        new(id, TitleKind.Show, name, null, year, 50, 8.0, null, null);

    private static SearchCandidate FilmHit(int id, string name, int? year) =>
        new(id, TitleKind.Movie, name, null, year, 50, 7.0, null, null);

    private static TitleDetails ShowTitle(int id, string name, int? year, params int[] seasons) =>
        new(id, TitleKind.Show, name, year, null, "A show.", 8.0, "/p.jpg", 45, seasons);

    private static TitleDetails FilmTitle(int id, string name, int? year) =>
        new(id, TitleKind.Movie, name, year, null, "A film.", 7.0, "/f.jpg", 120, []);

    private static SeasonDetails Season(int season, params string[] names) =>
        new(season, names.Select((name, i) => new EpisodeDetails(season, i + 1, name, 45, null)).ToList());

    [Fact]
    public async Task TranslatedPart_MatchesFromTheLibraryBeforeTitleSearch()
    {
        var fixture = NumberingFixtureTests.Load("bleach");
        var part = fixture.Files.Where(f => f.Path.Normalize().Contains("війна 3 - ", StringComparison.Ordinal)).ToList();
        Assert.Equal(14, part.Count);
        const string seed = @"Bleach\Bleach.S01E01.mkv";
        _lib.File(seed);
        foreach (var file in part) _lib.File(file.Path);
        await Scan();

        var details = ShowTitle(30984, fixture.Name, fixture.Year, 1, 2);
        _tmdb.OnTitle(details);
        foreach (var season in fixture.Seasons) _tmdb.OnSeason(30984, season);
        _tmdb.Numberings[30984] = fixture.Numbering;
        new MetadataCacheStore(_db).PutNumbering(30984, fixture.Numbering, _clock.GetUtcNow());
        var show = _titles.Upsert(details);
        _matches.SetMatch(Row(seed).Id, show, [], 1, "auto");
        await Run();

        foreach (var file in part)
        {
            var id = Row(file.Path).Id;
            Assert.Equal("Bleach", LinkedTitleName(id));
            Assert.Equal(Assert.Single(file.Expected!), Scalar<string>(
                "SELECT e.season || 'x' || e.number FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id",
                new { id }));
        }

        Assert.Empty(_tmdb.Searches);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task TranslatedSeason_RequiresOneShow_AndNeverGuessesSeasonOne(int count)
    {
        const string rel = @"Les Voyageurs Le retour 3\Les Voyageurs Le retour 3 - 01.mkv";
        _lib.File(rel);
        // A bare "- 01" is an episode only beside siblings numbered the same way.
        _lib.File(@"Les Voyageurs Le retour 3\Les Voyageurs Le retour 3 - 02.mkv");
        _lib.File(@"Les Voyageurs Le retour 3\Les Voyageurs Le retour 3 - 03.mkv");
        for (var id = 1; id <= count; id++) _lib.File($"Seed{id}.S01E01.mkv");
        await Scan();
        for (var id = 1; id <= count; id++)
        {
            var details = ShowTitle(id, $"Travellers {id}", 2010, 1, 2);
            _tmdb.OnTitle(details).OnSeason(id, Season(1, "First")).OnSeason(id, Season(2, "Return"));
            var numbering = new ShowNumbering([new(1, ["Les Voyageurs"]), new(2, ["Le retour"])], []);
            new MetadataCacheStore(_db).PutNumbering(id, numbering, _clock.GetUtcNow());
            _tmdb.Numberings[id] = numbering;
            _matches.SetMatch(Row($"Seed{id}.S01E01.mkv").Id, _titles.Upsert(details), [], 1, "auto");
        }

        await Run();
        var file = Row(rel);
        Assert.Equal("review", file.Status);
        Assert.Equal(MediaKind.Episode, file.Parsed.Kind);
        Assert.Equal("Les Voyageurs Le retour 3", file.Parsed.Title);
        Assert.Equal(count == 1, LinkedTitleName(file.Id) == "Travellers 1");
        Assert.Equal(count, Scalar<int>("SELECT COUNT(*) FROM review_candidates WHERE file_id = @id", new { id = file.Id }));
    }

    [Fact]
    public async Task WithoutAKey_FilesWait_AndMatchByTheirNumbersOnceWikidataIsOn()
    {
        _settings.Save(new AppSettings());
        _lib.File(@"Lost\Lost.S01E02.Walkabout.mkv");
        _lib.File(@"Lost\Lost.S01E05.mkv");
        _tmdb.OnSearch("Lost", null, TitleKind.Show, ShowHit(-411008, "Lost", 2004))
            .OnTitle(ShowTitle(-411008, "Lost", 2004) with { From = TitleSource.Wikidata, PosterPath = null })
            .OnSeason(-411008, new SeasonDetails(1, []) { From = TitleSource.Wikidata });
        _tmdb.Unavailable = UnavailableReason.NoKey;
        await Scan();
        await Run();
        Assert.Equal("Lost", Row(@"Lost\Lost.S01E05.mkv").Parsed.Title);
        Assert.NotEqual("matched", Row(@"Lost\Lost.S01E05.mkv").Status);

        _tmdb.Unavailable = null;
        _settings.Update(s => s with { Wikidata = true });
        await Run();

        Assert.All([@"Lost\Lost.S01E02.Walkabout.mkv", @"Lost\Lost.S01E05.mkv"], path => Assert.Equal("matched", Row(path).Status));
        using var connection = _db.Open();
        Assert.Equal(["2 Walkabout", "5 "], connection.Query<string>("SELECT number || ' ' || coalesce(name, '') FROM episodes ORDER BY number"));
    }

    private void KnowLost()
    {
        _tmdb.OnSearch("Lost", null, TitleKind.Show, ShowHit(4607, "Lost", 2004))
            .OnTitle(ShowTitle(4607, "Lost", 2004, 1, 2))
            .OnSeason(4607, Season(1, "Pilot", "Walkabout"))
            .OnSeason(4607, Season(2, "Man of Science", "Adrift"));
    }

    private void KnowHeat()
    {
        _tmdb.OnSearch("Heat", 1995, TitleKind.Movie, FilmHit(949, "Heat", 1995))
            .OnTitle(FilmTitle(949, "Heat", 1995));
    }

    private async Task Scan() => await _scanner.ScanAsync(_folder, Ct);

    private Task Run() => _service.RunPendingAsync(Ct);

    private MediaFileRow Row(string relPath) => _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath);

    private void ClearProviderCalls()
    {
        _tmdb.Searches.Clear();
        _tmdb.ImdbLookups.Clear();
        _tmdb.TitleFetches.Clear();
        _tmdb.SeasonFetches.Clear();
    }

    private T Scalar<T>(string sql, object? args = null)
    {
        using var conn = _db.Open();
        return conn.ExecuteScalar<T>(sql, args)!;
    }

    private string LinkedTitleName(int fileId) => Scalar<string>(
        "SELECT t.name FROM file_titles ft JOIN titles t ON t.id = ft.title_id WHERE ft.file_id = @fileId", new { fileId });

    private string LinkSource(int fileId) =>
        Scalar<string>("SELECT source FROM file_titles WHERE file_id = @fileId", new { fileId });

    [Fact]
    public async Task Matched_StoresTitleEpisodesAndStatus()
    {
        KnowLost();
        KnowHeat();
        _lib.File(@"Lost\Season 1\Lost.S01E02.mkv");
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        var episode = Row(@"Lost\Season 1\Lost.S01E02.mkv");
        var movie = Row("Heat (1995).mkv");
        Assert.Equal("matched", episode.Status);
        Assert.Equal("matched", movie.Status);

        var show = _titles.ByTmdb(4607, TitleKind.Show);
        Assert.NotNull(show);
        Assert.Equal("Lost", show.Name);
        Assert.Equal(2004, show.Year);
        Assert.Equal("A show.", show.Overview);
        Assert.NotNull(show.FetchedAt);
        Assert.Equal("Lost", LinkedTitleName(episode.Id));
        Assert.Equal("auto", LinkSource(episode.Id));

        // The whole season is stored. The file points at episode 2 only.
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM episodes WHERE title_id = @id", new { id = show.Id }));
        Assert.Equal("Walkabout", Scalar<string>(
            "SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id",
            new { id = episode.Id }));

        Assert.Equal("Heat", LinkedTitleName(movie.Id));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_episodes WHERE file_id = @id", new { id = movie.Id }));
        Assert.Equal(0, _hub.Current.PendingIdentification);
    }

    [Fact]
    public async Task AlreadyMatched_NoProviderCalls()
    {
        KnowLost();
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        await Scan();
        await Run();
        ClearProviderCalls();
        var probed = _probe.Paths.Count;

        await Scan();
        await Run();

        Assert.Empty(_tmdb.Searches);
        Assert.Empty(_tmdb.TitleFetches);
        Assert.Empty(_tmdb.SeasonFetches);
        Assert.Equal(probed, _probe.Paths.Count);
        Assert.Equal("matched", Row(@"Lost\Season 1\Lost.S01E01.mkv").Status);
    }

    [Fact]
    public async Task Duration_IsProbedOncePerFile_AndStored()
    {
        KnowHeat();
        _probe.Result = 6000;
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        Assert.Single(_probe.Paths);
        Assert.Equal(6000, Row("Heat (1995).mkv").DurationS);
    }

    [Fact]
    public async Task Tags_AreReadWithTheDuration_AndStored()
    {
        KnowHeat();
        _probe.Tags = new FileTags(Title: "Heat", CoverStream: 2);
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        Assert.Single(_probe.Paths);
        Assert.Equal(new FileTags(Title: "Heat", CoverStream: 2), Row("Heat (1995).mkv").Tags);
    }

    [Fact]
    public async Task AFileWithItsDurationButNoTags_IsReadOnceMore_AndKeepsItsDuration()
    {
        KnowHeat();
        _probe.Result = 1;
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        _files.SetDuration(Row("Heat (1995).mkv").Id, 6000); // a library from before tags were kept

        await Run();
        await Run();

        Assert.Single(_probe.Paths);
        Assert.Equal((6000, FileTags.None), (Row("Heat (1995).mkv").DurationS, Row("Heat (1995).mkv").Tags));
    }

    [Fact]
    public async Task WithoutFfprobe_NoTagsAreStored()
    {
        KnowHeat();
        _probe.Tags = null;
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        Assert.Equal(("matched", null), (Row("Heat (1995).mkv").Status, Row("Heat (1995).mkv").Tags));
    }

    [Fact]
    public async Task AnIdTagInsideTheFile_MatchesAFileWithAUselessName()
    {
        _tmdb.OnTitle(FilmTitle(949, "Heat", 1995));
        _probe.Tags = new FileTags(TmdbId: 949, TmdbKind: TitleKind.Movie);
        _lib.File(@"VTS_01_1.mkv");
        await Scan();

        await Run();

        Assert.Equal("matched", Row("VTS_01_1.mkv").Status);
        Assert.Empty(_tmdb.Searches);
    }

    [Fact]
    public async Task Offline_FileGetsProvisionalTitle_StatusOffline()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;
        _networkUp = false;
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E02.mkv");
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        var first = Row(@"Lost\Season 1\Lost.S01E01.mkv");
        var second = Row(@"Lost\Season 1\Lost.S01E02.mkv");
        var movie = Row("Heat (1995).mkv");
        Assert.All(new[] { first, second, movie }, f => Assert.Equal("offline", f.Status));
        Assert.Equal("Lost", LinkedTitleName(first.Id));
        Assert.Equal("Heat", LinkedTitleName(movie.Id));
        Assert.Equal("auto", LinkSource(first.Id));
        Assert.Equal(0.0, Scalar<double>("SELECT confidence FROM file_titles WHERE file_id = @id", new { id = first.Id }));

        // Both episodes share one provisional show. The film keeps its year.
        Assert.Equal(
            Scalar<int>("SELECT title_id FROM file_titles WHERE file_id = @id", new { id = first.Id }),
            Scalar<int>("SELECT title_id FROM file_titles WHERE file_id = @id", new { id = second.Id }));
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id IS NULL"));
        Assert.Equal("show", Scalar<string>("SELECT kind FROM titles WHERE name = 'Lost'"));
        Assert.Equal(1995, Scalar<int>("SELECT year FROM titles WHERE name = 'Heat'"));
        Assert.False(_connectivity.IsOnline);
        Assert.Equal(3, _hub.Current.PendingIdentification);
    }

    /// <summary>A clock whose timers never fire by themselves. A test fires them.</summary>
    private sealed class HeldClock : TimeProvider
    {
        public List<(TimeSpan Due, TimerCallback Callback)> Timers { get; } = [];

        public DateTimeOffset Now { get; set; } = new(2026, 10, 28, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            Timers.Add((dueTime, _ => callback(state)));
            return new NoTimer();
        }

        private sealed class NoTimer : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => true;

            public void Dispose()
            {
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    [Fact]
    public async Task RequestLimitReached_PausesWithoutReportingOffline_AndContinuesLater()
    {
        var held = new HeldClock();
        using var service = new IdentificationService(_db, _tmdb, _probe, _connectivity, _settings, _hub, held);
        _tmdb.Unavailable = UnavailableReason.RateLimited;
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await service.RunPendingAsync(Ct);

        // The connection is fine, so nothing says offline. The file waits and the log says why.
        Assert.True(_connectivity.IsOnline);
        Assert.Equal("offline", Row("Heat (1995).mkv").Status); // the status a file waits in
        var line = Assert.Single(_hub.Recent);
        Assert.Equal(("Identification paused until 12:10.", "TMDB request limit reached. 1 left to identify."), (line.Message, line.Hint));
        Assert.Equal(1, _hub.Current.PendingIdentification);
        Assert.Equal(
            new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, held.Now + IdentificationService.ResumeAfterLimit),
            _hub.Current.IdentificationPause);

        // One timer brings it back, and a second pause does not stack another.
        var timer = Assert.Single(held.Timers);
        Assert.Equal(TimeSpan.FromMinutes(10), timer.Due);

        _tmdb.Unavailable = null;
        timer.Callback(null);
        await service.WhenIdleAsync();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Null(_hub.Current.IdentificationPause);
        Assert.Empty(_hub.Recent); // the pause's line left with the pause
    }

    [Fact]
    public async Task RequestLimitReached_ResumesWhenTheAllowanceFreesUp_AndSaysSo()
    {
        var held = new HeldClock();
        using var service = new IdentificationService(_db, _tmdb, _probe, _connectivity, _settings, _hub, held);
        _settings.Save(new AppSettings { OmdbKey = "only-omdb" });
        (_tmdb.Unavailable, _tmdb.Service, _tmdb.RetryAt) = (UnavailableReason.RateLimited, ApiService.Omdb, held.Now + TimeSpan.FromHours(20));
        _lib.File(@"Heat (1995).mkv");
        _lib.File(@"Ronin (1998).mkv");
        await Scan();

        await service.RunPendingAsync(Ct);

        // An OMDb day: the wait is the one the budget gave, and the time shown is of another day.
        var due = TimeSpan.FromHours(20) + TimeSpan.FromSeconds(1);
        Assert.Equal(due, Assert.Single(held.Timers).Due);
        Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Omdb, held.Now + due), _hub.Current.IdentificationPause);
        var line = Assert.Single(_hub.Recent);
        Assert.Equal(("Identification paused until 29 Oct 08:01.", "OMDb request limit reached. 2 left to identify."), (line.Message, line.Hint));
        Assert.True(_connectivity.IsOnline);
    }

    [Fact]
    public async Task AFileOmdbCannotPlaceInTmdbsPlace_WaitsForTmdb_WhileTheOthersAreMatched()
    {
        var held = new HeldClock();
        MetadataProblem? standIn = new(UnavailableReason.RateLimited, ApiService.Tmdb, held.Now + TimeSpan.FromMinutes(40));
        using var service = new IdentificationService(_db, _tmdb, _probe, _connectivity, _settings, _hub, held, () => standIn);
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        _lib.File(@"Ronin (1998).mkv");
        await Scan();

        await service.RunPendingAsync(Ct);

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Equal("offline", Row("Ronin (1998).mkv").Status); // waits, and is not in Needs review
        Assert.Equal(1, _hub.Current.PendingIdentification);
        var due = TimeSpan.FromMinutes(40) + TimeSpan.FromSeconds(1);
        Assert.Equal(new MetadataProblem(UnavailableReason.RateLimited, ApiService.Tmdb, held.Now + due), _hub.Current.IdentificationPause);

        standIn = null;
        Assert.Single(held.Timers).Callback(null);
        await service.WhenIdleAsync();

        Assert.Equal("review", Row("Ronin (1998).mkv").Status);
        Assert.Null(_hub.Current.IdentificationPause);
    }

    [Fact]
    public async Task AKeyBlock_IsLiftedByASecondKey()
    {
        _tmdb.Unavailable = UnavailableReason.KeyRejected;
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        _service.Start();
        await _service.WhenIdleAsync();
        Assert.Equal("offline", Row("Heat (1995).mkv").Status);

        _tmdb.Unavailable = null;
        _settings.Save(_settings.Load() with { OmdbKey = "second" });
        await _service.WhenIdleAsync();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
    }

    [Fact]
    public async Task AServerErrorForOneFile_SendsItToReview_AndTheRunGoesOn()
    {
        _tmdb.FailingSearches.Add("broken");
        KnowHeat();
        _lib.File(@"Broken (2001).mkv");
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        var broken = Row("Broken (2001).mkv");
        Assert.Equal("review", broken.Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM review_candidates WHERE file_id = @id", new { id = broken.Id }));
        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.True(_connectivity.IsOnline);
        Assert.Equal(0, _hub.Current.PendingIdentification);
        Assert.Null(_hub.Current.IdentificationPause);
        Assert.DoesNotContain(_hub.Recent, e => e.Message.Contains("paused", StringComparison.Ordinal));

        // It is not asked about again a minute later: only a person, or a rescan of a changed file, brings it back.
        ClearProviderCalls();
        await Run();
        Assert.Empty(_tmdb.Searches);
    }

    // The numbers don't fit the show, so the plain ones would be a guess until its other numberings can be read.
    [Theory]
    [InlineData(UnavailableReason.Offline, "offline")]
    [InlineData(UnavailableReason.RateLimited, "offline")]
    [InlineData(UnavailableReason.ServerError, "review")]
    public async Task OtherNumberingsThatCannotBeRead_LeaveTheFileUnmatched(UnavailableReason reason, string status)
    {
        // Nothing brings the run back while the test looks: no timer fires and the network stays down.
        using var service = new IdentificationService(_db, _tmdb, _probe, _connectivity, _settings, _hub, new HeldClock());
        _networkUp = false;
        KnowLost();
        _tmdb.NumberingUnavailable = reason;
        _lib.File(@"Lost\Lost.S01E07.mkv");
        await Scan();

        await service.RunPendingAsync(Ct);

        Assert.Equal([4607], _tmdb.NumberingFetches);
        Assert.Equal(status, Row(@"Lost\Lost.S01E07.mkv").Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id IS NOT NULL"));
    }

    [Fact]
    public async Task IdsTmdbDoesNotHave_AreAnswers_AndNeverStopTheRun()
    {
        KnowHeat();
        string[] stale = ["Alien (1979) {tmdb-1}.mkv", "Brazil (1985) {tmdb-2}.mkv", "Casino (1995) {tmdb-3}.mkv", "Ronin (1998) {tmdb-4}.mkv",
            "Twins (1988) {tmdb-5}.mkv", "Up (2009) {tmdb-6}.mkv"];
        foreach (var file in stale) _lib.File(file);
        _lib.File("Zodiac (2007) {tmdb-949}.mkv");
        await Scan();

        await Run();

        Assert.All(stale, file => Assert.Equal("review", Row(file).Status));
        Assert.Equal("matched", Row("Zodiac (2007) {tmdb-949}.mkv").Status);
        Assert.Null(_hub.Current.IdentificationPause);
    }

    [Fact]
    public async Task ServerErrorsInARow_StopTheRun_NamingTheService_WithATimedResume_AndWithoutGoingOffline()
    {
        var held = new HeldClock();
        using var service = new IdentificationService(_db, _tmdb, _probe, _connectivity, _settings, _hub, held);
        (_tmdb.Unavailable, _tmdb.Service) = (UnavailableReason.ServerError, ApiService.Tmdb);
        KnowHeat();
        string[] files = ["Alien (1979).mkv", "Brazil (1985).mkv", "Casino (1995).mkv", "Heat (1995).mkv", "Ronin (1998).mkv"];
        foreach (var file in files) _lib.File(file);
        await Scan();

        await service.RunPendingAsync(Ct);

        // Nothing was answered, so no file is left for a person to review: all five wait for the next run.
        Assert.All(files, file => Assert.Equal("offline", Row(file).Status));
        Assert.Equal(5, _hub.Current.PendingIdentification);
        Assert.True(_connectivity.IsOnline);
        Assert.Equal(
            new MetadataProblem(UnavailableReason.ServerError, ApiService.Tmdb, held.Now + IdentificationService.ResumeAfterLimit),
            _hub.Current.IdentificationPause);
        var line = Assert.Single(_hub.Recent);
        Assert.Equal(("Identification paused until 12:10.", "TMDB isn't answering. 5 left to identify."), (line.Message, line.Hint));
        var timer = Assert.Single(held.Timers);
        Assert.Equal(IdentificationService.ResumeAfterLimit, timer.Due);

        _tmdb.Unavailable = null;
        timer.Callback(null);
        await service.WhenIdleAsync();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Equal(0, _hub.Current.PendingIdentification);
        Assert.Null(_hub.Current.IdentificationPause);
        Assert.Empty(_hub.Recent);
    }

    [Theory]
    [InlineData(UnavailableReason.Offline, null, "Offline. It resumes when the connection is back.")]
    [InlineData(UnavailableReason.KeyRejected, ApiService.Tmdb, "TMDB rejected the key. Check it in Settings.")]
    public async Task AStoppedRun_PublishesWhyItsFilesWait(UnavailableReason reason, ApiService? service, string hint)
    {
        (_tmdb.Unavailable, _tmdb.Service) = (reason, service);
        _networkUp = reason != UnavailableReason.Offline;
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        Assert.Equal(new MetadataProblem(reason, ApiService.Tmdb), _hub.Current.IdentificationPause);
        var line = Assert.Single(_hub.Recent, e => e.Key is not null);
        Assert.Equal(("Identification paused.", hint), (line.Message, line.Hint));
    }

    [Fact]
    public async Task ARejectedKey_IsTriedAgain_WhenTheBlockIsLifted()
    {
        _tmdb.Unavailable = UnavailableReason.KeyRejected;
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        await Run();
        _tmdb.Unavailable = null; // the same key works now, as after OMDb's activation e-mail
        await Run();
        Assert.Equal("offline", Row("Heat (1995).mkv").Status);

        _service.LiftKeyBlock(); // the key was saved again, or the library rescanned
        await _service.WhenIdleAsync();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Null(_hub.Current.IdentificationPause);
    }

    [Fact]
    public async Task ARejectedKey_IsTriedAgain_WhenARequestMadeElsewhereWorksWithIt()
    {
        (_tmdb.Unavailable, _tmdb.Service) = (UnavailableReason.KeyRejected, ApiService.Tmdb);
        _hub.SetKeyState(KeyState.Rejected); // what the client reports with the rejection
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        _service.Start();
        await _service.WhenIdleAsync();
        Assert.Equal("offline", Row("Heat (1995).mkv").Status);

        _tmdb.Unavailable = null;
        _hub.SetKeyState(KeyState.Ok); // a search the person made got an answer
        await _service.WhenIdleAsync();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
    }

    [Fact]
    public async Task ARuleForATmdbShow_WithOnlyAnOmdbKey_SendsItsFileToReview_AndTheRunGoesOn()
    {
        _settings.Save(new AppSettings { OmdbKey = "only-omdb" });
        _tmdb.FailingTitles[4607] = new MetadataUnavailableException(UnavailableReason.NoKey, "No TMDB key is set.", service: ApiService.Tmdb);
        KnowHeat();
        _lib.File(@"Lost\Season 1\Lost.S01E05.mkv");
        _lib.File(@"Zulu\Heat (1995).mkv");
        await Scan();
        var showId = _titles.Upsert(ShowTitle(4607, "Lost", 2004, 1, 2));
        _titles.UpsertEpisodes(showId, Season(1, "Pilot", "Walkabout")); // no fifth episode: the season is asked for again
        _matches.AddRule(_folder.Id, "Lost", "Lost", showId);

        await Run();

        Assert.Equal("review", Row(@"Lost\Season 1\Lost.S01E05.mkv").Status);
        Assert.Equal("matched", Row(@"Zulu\Heat (1995).mkv").Status);
        Assert.Null(_hub.Current.IdentificationPause);
        Assert.Equal(0, _hub.Current.PendingIdentification);
    }

    [Fact]
    public async Task Review_StoresCandidates_AndProvisionalTitle()
    {
        _tmdb.OnSearch("Heat", 1995, TitleKind.Movie, FilmHit(1, "Heat Wave", 1990), FilmHit(2, "Heated", 1996));
        _lib.File(@"Heat (1995).mkv");
        await Scan();

        await Run();

        var movie = Row("Heat (1995).mkv");
        Assert.Equal("review", movie.Status);
        Assert.Equal("Heat", LinkedTitleName(movie.Id));
        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM review_candidates WHERE file_id = @id", new { id = movie.Id }));
        Assert.Equal(0, _hub.Current.PendingIdentification);
    }

    [Fact]
    public async Task LaterMatch_ReplacesProvisionalTitle_AndDeletesIt()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;
        _networkUp = false;
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        await Run();
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id IS NULL"));

        _tmdb.Unavailable = null;
        _networkUp = true;
        KnowHeat();
        await Wait.UntilAsync(() => _connectivity.IsOnline);
        await Run();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id IS NULL"));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM file_titles"));
    }

    [Fact]
    public async Task ConnectivityRestored_ProcessesOfflineFiles()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;
        _networkUp = false;
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        _service.Start();
        await _service.WhenIdleAsync();
        Assert.Equal("offline", Row("Heat (1995).mkv").Status);

        _tmdb.Unavailable = null;
        _networkUp = true;

        await Wait.UntilAsync(() => Row("Heat (1995).mkv").Status == "matched");
        Assert.Contains(TimeSpan.FromSeconds(60), _clock.Delays);
        await Wait.UntilAsync(() => _hub.Current.PendingIdentification == 0);
    }

    [Fact]
    public async Task KeyRejected_PausesQueue_ResumesOnKeyChange()
    {
        _tmdb.Unavailable = UnavailableReason.KeyRejected;
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        _service.Start();
        await _service.WhenIdleAsync();
        Assert.Equal("offline", Row("Heat (1995).mkv").Status);

        // TMDB would answer now, but the key has not changed, so nothing is asked.
        _tmdb.Unavailable = null;
        await Run();
        _settings.Save(new AppSettings { TmdbKey = "first-key", CustomPlayerPath = "x" });
        await _service.WhenIdleAsync();
        Assert.Equal("offline", Row("Heat (1995).mkv").Status);
        Assert.Empty(_tmdb.Searches);

        _settings.Save(new AppSettings { TmdbKey = "second-key" });
        await _service.WhenIdleAsync();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
    }

    [Fact]
    public async Task NoKey_WaitsForAKey()
    {
        _settings.Save(new AppSettings());
        _tmdb.Unavailable = UnavailableReason.NoKey;
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        _service.Start();
        await _service.WhenIdleAsync();
        Assert.Equal("offline", Row("Heat (1995).mkv").Status);

        _tmdb.Unavailable = null;
        _settings.Save(new AppSettings { TmdbKey = "new-key" });
        await _service.WhenIdleAsync();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
    }

    [Fact]
    public async Task Rule_AppliesToSameShowFolderAndTitle_Only()
    {
        _lib.File(@"Lost\Season 1\Lost.S01E02.mkv");
        _lib.File(@"Other\Season 1\Lost.S01E02.mkv");
        _lib.File("Lost (2004).mkv");
        _lib.File(@"Lost\Lost (2004).mkv");
        await Scan();
        var showId = _titles.Upsert(ShowTitle(4607, "Lost", 2004, 1, 2));
        _titles.UpsertEpisodes(showId, Season(1, "Pilot", "Walkabout"));
        _matches.AddRule(_folder.Id, "Lost", "Lost", showId);

        await Run();

        var ruled = Row(@"Lost\Season 1\Lost.S01E02.mkv");
        Assert.Equal("matched", ruled.Status);
        Assert.Equal("rule", LinkSource(ruled.Id));
        Assert.Equal("Lost", LinkedTitleName(ruled.Id));
        Assert.Equal("Walkabout", Scalar<string>(
            "SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id",
            new { id = ruled.Id }));

        // The rule is for one show folder and one parsed title.
        foreach (var rel in new[] { @"Other\Season 1\Lost.S01E02.mkv", "Lost (2004).mkv", @"Lost\Lost (2004).mkv" })
        {
            var file = Row(rel);
            Assert.NotEqual("matched", file.Status);
            Assert.NotEqual("rule", LinkSource(file.Id));
        }

        // The stored show answered the rule: TMDB was only asked about the other three files, and for the show's
        // specials on behalf of the film in its folder.
        Assert.DoesNotContain(_tmdb.TitleFetches, f => f.TmdbId == 4607);
        Assert.Equal([(4607, 0)], _tmdb.SeasonFetches);
    }

    [Fact]
    public async Task Rule_FindsEpisodesByTitle_WhenTheNumberDisagreesOrIsMissing()
    {
        _tmdb.OnTitle(ShowTitle(615, "Futurama", 1999, 0, 1, 4, 5))
            .OnSeason(615, Season(0, "Futurama: The Lost Adventure"))
            .OnSeason(615, Season(1, "Space Pilot 3000"))
            .OnSeason(615, Season(4, "Roswell That Ends Well", "A Tale of Two Santas"))
            .OnSeason(615, Season(5, "Crimes of the Hot", "Kif Gets Knocked Up a Notch", "Obsoletely Fabulous"));
        _lib.File(@"Futurama\Season 04\S04E01 Kif Gets Knocked Up a Notch.mkv");
        _lib.File(@"Futurama\Season 04\S04E13 Obsoletely Fabulous.mkv");
        _lib.File(@"Futurama\Season 04\S04E02 A Tale of Two Santas.mkv");
        await Scan();
        var showId = _titles.Upsert(ShowTitle(615, "Futurama", 1999, 0, 1, 4, 5));
        _titles.UpsertEpisodes(showId, Season(4, "Roswell That Ends Well", "A Tale of Two Santas"));
        _matches.AddRule(_folder.Id, "Futurama", "Futurama", showId);

        await Run();

        string EpisodeOf(string rel) => Scalar<string>(
            "SELECT e.season || 'x' || e.number || ' ' || e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id",
            new { id = Row(rel).Id });
        Assert.All(_files.ByFolder(_folder.Id), f => Assert.Equal("matched", f.Status));
        Assert.Equal("5x2 Kif Gets Knocked Up a Notch", EpisodeOf(@"Futurama\Season 04\S04E01 Kif Gets Knocked Up a Notch.mkv"));
        Assert.Equal("5x3 Obsoletely Fabulous", EpisodeOf(@"Futurama\Season 04\S04E13 Obsoletely Fabulous.mkv"));
        Assert.Equal("4x2 A Tale of Two Santas", EpisodeOf(@"Futurama\Season 04\S04E02 A Tale of Two Santas.mkv"));
        // Each season once in the run. Season 4 came from the stored episodes.
        Assert.Equal([(615, 0), (615, 1), (615, 5)], _tmdb.SeasonFetches.Order());
    }

    [Fact]
    public async Task Rule_TitleNamingNoEpisode_IsMatchedToTheShowWithoutAnEpisode()
    {
        _tmdb.OnTitle(ShowTitle(615, "Futurama", 1999, 0, 4, 5))
            .OnSeason(615, Season(0, "Futurama: The Lost Adventure"))
            .OnSeason(615, Season(4, "Roswell That Ends Well", "A Tale of Two Santas"))
            .OnSeason(615, Season(5, "Crimes of the Hot"));
        _lib.File(@"Futurama\Season 04\S04E01 Not An Episode Anywhere.mkv");
        await Scan();
        var showId = _titles.Upsert(ShowTitle(615, "Futurama", 1999, 0, 4, 5));
        _matches.AddRule(_folder.Id, "Futurama", "Futurama", showId);

        await Run();

        var file = Row(@"Futurama\Season 04\S04E01 Not An Episode Anywhere.mkv");
        Assert.Equal("matched", file.Status);
        Assert.Equal("Futurama", LinkedTitleName(file.Id));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_episodes WHERE file_id = @id", new { id = file.Id }));
    }

    [Theory]
    [InlineData("Old Working Name")] // the stored episode has another name
    [InlineData(null)] // the stored season lacks the episode
    public async Task Rule_StoredNameDisagreesOrEpisodeIsNew_RefreshesTheStaleStoredSeason(string? storedThirdName)
    {
        _tmdb.OnTitle(ShowTitle(615, "Futurama", 1999, 4))
            .OnSeason(615, Season(4, "Roswell That Ends Well", "A Tale of Two Santas", "Brand New One"));
        _lib.File(@"Futurama\Season 04\S04E03 Brand New One.mkv");
        await Scan();
        var showId = _titles.Upsert(ShowTitle(615, "Futurama", 1999, 4));
        string[] stored = storedThirdName is null
            ? ["Roswell That Ends Well", "A Tale of Two Santas"]
            : ["Roswell That Ends Well", "A Tale of Two Santas", storedThirdName];
        _titles.UpsertEpisodes(showId, Season(4, stored));
        _matches.AddRule(_folder.Id, "Futurama", "Futurama", showId);

        await Run();

        var file = Row(@"Futurama\Season 04\S04E03 Brand New One.mkv");
        Assert.Equal("matched", file.Status);
        Assert.Equal("rule", LinkSource(file.Id));
        Assert.Equal("Brand New One", Scalar<string>(
            "SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id",
            new { id = file.Id }));
    }

    [Fact]
    public async Task SegmentedTitles_ReadEachSeasonOncePerRun()
    {
        _tmdb.OnTitle(ShowTitle(387, "SpongeBob", 1999, 0, 4, 5, 6))
            .OnSeason(387, Season(0, "Christmas Who?"))
            .OnSeason(387, Season(4, "Rise and Shine", "Waiting", "Sing a Song of Patrick"))
            .OnSeason(387, Season(5, "Boat Smarts", "Fungus Among Us", "The Krusty Sponge"))
            .OnSeason(387, Season(6, "Krabby Road"));
        _lib.File(@"SpongeBob\Season 05\S05E01 Rise and Shine & Waiting & Fungus Among Us.mkv");
        _lib.File(@"SpongeBob\Season 05\S05E02 The Krusty Sponge & Sing a Song of Patrick.mkv");
        await Scan();
        var showId = _titles.Upsert(ShowTitle(387, "SpongeBob", 1999, 0, 4, 5, 6));
        _matches.AddRule(_folder.Id, "SpongeBob", "SpongeBob", showId);

        await Run();

        string EpisodesOf(string rel) => Scalar<string>(
            """
            SELECT group_concat(k, ' ; ') FROM (
                SELECT e.season || 'x' || e.number AS k FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id
                WHERE fe.file_id = @id ORDER BY e.season, e.number)
            """,
            new { id = Row(rel).Id });
        Assert.Equal("4x1 ; 4x2 ; 5x2", EpisodesOf(@"SpongeBob\Season 05\S05E01 Rise and Shine & Waiting & Fungus Among Us.mkv"));
        Assert.Equal("4x3 ; 5x3", EpisodesOf(@"SpongeBob\Season 05\S05E02 The Krusty Sponge & Sing a Song of Patrick.mkv"));
        Assert.Equal(_tmdb.SeasonFetches.Distinct().Order(), _tmdb.SeasonFetches.Order());
    }

    [Fact]
    public async Task OlderParserVersion_RepairsSeparatedEpisodeMarkers_WithoutOverwritingUserMatches()
    {
        const string first = @"Attack on Titan 2013-2023 BDRip 1080p HEVC\Attack on Titan S01 2013 BDRip 1080p HEVC\Attack on Titan S01 E01 2013 BDRip 1080p HEVC.mkv";
        const string later = @"Attack on Titan 2013-2023 BDRip 1080p HEVC\Attack on Titan S04 Part 2 2022 BDRip 1080p HEVC\Attack on Titan S04 Part 2 E17 2022 BDRip 1080p HEVC.mkv";
        const string ova = @"Attack on Titan 2013-2023 BDRip 1080p HEVC\Attack on Titan OVA-1 2013 BDRip 1080p HEVC\Attack on Titan OVA-1 E01 2013 BDRip 1080p HEVC.mkv";
        const string chosen = @"Another Show\Another Show S01 E01.mkv";
        foreach (var rel in new[] { first, later, ova, chosen }) _lib.File(rel);
        await Scan();
        var wrong = _titles.Upsert(FilmTitle(100, "Wrong Film", 2022));
        foreach (var rel in new[] { first, later, ova }) _matches.SetMatch(Row(rel).Id, wrong, [], 1.0, "auto");
        var user = _titles.Upsert(ShowTitle(200, "User Show", 2001, 1));
        _matches.SetUserMatch(Row(chosen).Id, user, [], null);
        using (var conn = _db.Open()) conn.Execute("DELETE FROM meta");
        _tmdb.OnSearch("Attack on Titan", 2013, TitleKind.Show, ShowHit(1429, "Attack on Titan", 2013))
            .OnTitle(ShowTitle(1429, "Attack on Titan", 2013, 0, 1, 4))
            .OnSeason(1429, Season(1, "First"))
            .OnSeason(1429, Season(4, Enumerable.Range(1, 17).Select(n => $"Episode {n}").ToArray()))
            .OnSeason(1429, Season(0, "Special"));

        await Run();

        Assert.Equal("matched", Row(first).Status);
        Assert.Equal("matched", Row(later).Status);
        Assert.Equal("Attack on Titan", LinkedTitleName(Row(first).Id));
        Assert.Equal("Attack on Titan", LinkedTitleName(Row(later).Id));
        Assert.Equal("Episode 17", Scalar<string>("SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id", new { id = Row(later).Id }));
        Assert.Equal("review", Row(ova).Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_episodes WHERE file_id = @id", new { id = Row(ova).Id }));
        Assert.Equal("user", LinkSource(Row(chosen).Id));
        Assert.Equal("User Show", LinkedTitleName(Row(chosen).Id));
    }

    private const string AotRoot = @"Attack on Titan 2013-2023 BDRip 1080p HEVC\";
    private const string AotSeason = AotRoot + @"Attack on Titan S01 2013 BDRip 1080p HEVC\Attack on Titan S01 E01 2013 BDRip 1080p HEVC.mkv";
    private const string AotOva1First = AotRoot + @"Attack on Titan OVA-1 2013 BDRip 1080p HEVC\Attack on Titan OVA-1 E01 2013 BDRip 1080p HEVC.mkv";
    private const string AotOva1Second = AotRoot + @"Attack on Titan OVA-1 2013 BDRip 1080p HEVC\Attack on Titan OVA-1 E02 2013 BDRip 1080p HEVC.mkv";
    private const string AotOva2 = AotRoot + @"Attack on Titan OVA-2 2014 BDRip 1080p HEVC\Attack on Titan OVA-2 E01 2014 BDRip 1080p HEVC.mkv";

    private void KnowAttackOnTitan()
    {
        _probe.Result = 25 * 60;
        _tmdb.OnSearch("Attack on Titan", 2013, TitleKind.Show, ShowHit(1429, "Attack on Titan", 2013))
            .OnTitle(ShowTitle(1429, "Attack on Titan", 2013, 0, 1))
            .OnSeason(1429, Season(1, "First"))
            .OnSeason(1429, new SeasonDetails(0,
            [
                new EpisodeDetails(0, 1, "Ilse's Notebook", 25, new DateOnly(2013, 12, 9)),
                new EpisodeDetails(0, 2, "The Sudden Visitor", 25, new DateOnly(2014, 4, 9)),
                new EpisodeDetails(0, 3, "Chibi Theater 1", 3, new DateOnly(2014, 6, 1)),
                new EpisodeDetails(0, 4, "No Regrets 1", 25, new DateOnly(2014, 12, 9)),
            ]));
    }

    [Fact]
    public async Task OvaFolders_AreMatchedToTheShowsSpecialsByPosition()
    {
        KnowAttackOnTitan();
        foreach (var rel in new[] { AotOva2, AotOva1Second, AotSeason, AotOva1First }) _lib.File(rel);
        await Scan();

        await Run();

        Assert.All(_files.ByFolder(_folder.Id), f => Assert.Equal("matched", f.Status));
        Assert.Equal("0x1", EpisodeOf(AotOva1First));
        Assert.Equal("0x2", EpisodeOf(AotOva1Second));
        Assert.Equal("0x4", EpisodeOf(AotOva2));
        Assert.Equal("Attack on Titan", LinkedTitleName(Row(AotOva2).Id));
        Assert.Equal("auto", LinkSource(Row(AotOva2).Id));
        Assert.Equal("1x1", EpisodeOf(AotSeason));
    }

    [Fact]
    public async Task OvaFolder_WithAFileTheSpecialsDoNotHave_StaysInReview()
    {
        KnowAttackOnTitan();
        const string extra = AotRoot + @"Attack on Titan OVA-2 2014 BDRip 1080p HEVC\Attack on Titan OVA-2 E02 2014 BDRip 1080p HEVC.mkv";
        foreach (var rel in new[] { AotSeason, AotOva1First, AotOva1Second, AotOva2, extra }) _lib.File(rel);
        await Scan();

        await Run();

        Assert.Equal("matched", Row(AotSeason).Status);
        Assert.All(new[] { AotOva1First, AotOva1Second, AotOva2, extra }, rel => Assert.Equal("review", Row(rel).Status));
    }

    [Fact]
    public async Task OlderParserVersion_RedoesTheParse_AndRequeuesAllButUserAndRuleFiles()
    {
        const string southPark = @"South Park (1997)\Season 06\E01. Jared Has Aides (2002).mkv";
        const string lost = @"Lost\Season 1\Lost.S01E01.mkv";
        _lib.File(southPark);
        _lib.File(lost);
        await Scan();
        var sp = Row(southPark);
        var lostRow = Row(lost);
        var lostId = _titles.Upsert(ShowTitle(4607, "Lost", 2004, 1));
        _matches.SetUserMatch(lostRow.Id, lostId, [], null);

        // A row stored before AirYear: the air year was the show year, and the file went to review on it.
        using (var conn = _db.Open())
        {
            conn.Execute(
                "UPDATE files SET status = 'review', parsed_json = @json WHERE id = @id",
                new { id = sp.Id, json = """{"Kind":"Episode","Title":"South Park","Year":2002,"Season":6,"Episodes":[1],"EpisodeTitles":["Jared Has Aides"],"ShowFolder":"South Park (1997)","TmdbId":null,"ImdbId":null}""" });
            conn.Execute("DELETE FROM meta");
        }

        _tmdb.OnSearch("South Park", 1997, TitleKind.Show, ShowHit(2190, "South Park", 1997))
            .OnTitle(ShowTitle(2190, "South Park", 1997, 6))
            .OnSeason(2190, Season(6, "Jared Has Aides"));

        await Run();

        var redone = Row(southPark);
        Assert.Equal((1997, 2002), (redone.Parsed.Year, redone.Parsed.AirYear));
        Assert.Equal("matched", redone.Status);
        Assert.Equal("South Park", LinkedTitleName(redone.Id));
        Assert.Equal([("South Park", (int?)1997, TitleKind.Show)], _tmdb.Searches);

        // The user's match is left alone: not requeued, not asked about.
        Assert.Equal("matched", Row(lost).Status);
        Assert.Equal("user", LinkSource(lostRow.Id));
        Assert.Equal(PathParser.Version.ToString(CultureInfo.InvariantCulture),
            Scalar<string>("SELECT value FROM meta WHERE key = 'parser_version'"));
    }

    [Fact]
    public async Task RequeuedAutomaticMatch_KeepsItsTitleAndEpisodesWhileTmdbIsUnreachable_AndIsRedoneLater()
    {
        KnowLost();
        const string rel = @"Lost\Season 1\Lost.S01E02.mkv";
        _lib.File(rel);
        await Scan();
        await Run();
        var id = Row(rel).Id;
        using (var conn = _db.Open()) conn.Execute("DELETE FROM meta");
        _tmdb.Unavailable = UnavailableReason.Offline;
        _networkUp = false;

        await Run();

        // The library shows the same as before, but the file still waits to be identified again.
        Assert.Equal("pending", Row(rel).Status);
        Assert.Equal(4607, Scalar<int>(
            "SELECT t.tmdb_id FROM file_titles ft JOIN titles t ON t.id = ft.title_id WHERE ft.file_id = @id", new { id }));
        Assert.Equal("auto", LinkSource(id));
        Assert.Equal("Walkabout", Scalar<string>(
            "SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id", new { id }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id IS NULL"));

        ClearProviderCalls();
        _tmdb.Unavailable = null;
        _networkUp = true;
        _service.Start();

        await Wait.UntilAsync(() => Row(rel).Status == "matched");
        Assert.Contains(_tmdb.Searches, s => s.Title == "Lost");
        Assert.Equal("Walkabout", Scalar<string>(
            "SELECT e.name FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id", new { id }));
    }

    [Fact]
    public async Task OlderParserVersion_RequeuesAnAutomaticMatch_ButNotRuleOrNotMediaFiles()
    {
        KnowLost();
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        _lib.File(@"Mystery\Season 1\Mystery.S01E01.mkv");
        _lib.File("Heat (1995).mkv");
        await Scan();
        var ruleShow = _titles.Upsert(ShowTitle(777, "Mystery", 2010, 1));
        _titles.UpsertEpisodes(ruleShow, Season(1, "First"));
        _matches.AddRule(_folder.Id, "Mystery", "Mystery", ruleShow);
        await Run();
        Assert.Equal("auto", LinkSource(Row(@"Lost\Season 1\Lost.S01E01.mkv").Id));
        Assert.Equal("rule", LinkSource(Row(@"Mystery\Season 1\Mystery.S01E01.mkv").Id));
        _db.SetNotMedia(Row("Heat (1995).mkv").Id);
        // Without its rule, a requeued Mystery file would be searched for and end in review.
        using (var conn = _db.Open()) conn.Execute("DELETE FROM meta; DELETE FROM match_rules;");
        ClearProviderCalls();

        await Run();

        Assert.Equal(["Lost"], _tmdb.Searches.Select(s => s.Title).Distinct());
        Assert.Equal("matched", Row(@"Lost\Season 1\Lost.S01E01.mkv").Status);
        Assert.Equal("matched", Row(@"Mystery\Season 1\Mystery.S01E01.mkv").Status);
        Assert.Equal("rule", LinkSource(Row(@"Mystery\Season 1\Mystery.S01E01.mkv").Id));
        Assert.Equal("not_media", Row("Heat (1995).mkv").Status);
    }

    [Fact]
    public async Task SeasonsFetchedOncePerShow()
    {
        KnowLost();
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E02.mkv");
        _lib.File(@"Lost\Season 2\Lost.S02E01.mkv");
        _lib.File(@"Lost\Season 2\Lost.S02E02.mkv");
        await Scan();

        await Run();

        Assert.All(_files.ByFolder(_folder.Id), f => Assert.Equal("matched", f.Status));
        Assert.Equal(new[] { (4607, 1), (4607, 2) }, _tmdb.SeasonFetches.Order().ToArray());
        Assert.Single(_tmdb.TitleFetches);
    }

    [Fact]
    public async Task ShowIsSearchedOnce_HoweverManyAirYearsItsEpisodesCarry()
    {
        _tmdb.OnSearch("South Park", 1997, TitleKind.Show, ShowHit(2190, "South Park", 1997))
            .OnTitle(ShowTitle(2190, "South Park", 1997, 6, 13))
            .OnSeason(2190, Season(6, "Jared Has Aides", "Asspen"))
            .OnSeason(2190, Season(13, "The Ring"));
        _lib.File(@"South Park (1997) BDRip-AVC\Season 06\E01. Jared Has Aides (2002) BDRip-AVC.mkv");
        _lib.File(@"South Park (1997) BDRip-AVC\Season 06\E02. Asspen (2002) BDRip-AVC.mkv");
        _lib.File(@"South Park (1997) BDRip-AVC\Season 13\E01. The Ring (2009) BDRip-AVC.mkv");
        await Scan();

        await Run();

        Assert.All(_files.ByFolder(_folder.Id), f => Assert.Equal("matched", f.Status));
        Assert.Equal([("South Park", (int?)1997, TitleKind.Show)], _tmdb.Searches);
    }

    [Fact]
    public async Task UserMatch_IsNeverReidentified_AndIsRestoredToMatched()
    {
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        var file = Row("Heat (1995).mkv");
        var titleId = _titles.Upsert(FilmTitle(111, "Chosen By Hand", 1990));
        _matches.SetMatch(file.Id, titleId, [], 1.0, "user");
        using (var conn = _db.Open())
            conn.Execute("UPDATE files SET status = 'pending' WHERE id = @id", new { id = file.Id });

        await Run();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Equal("Chosen By Hand", LinkedTitleName(file.Id));
        Assert.Equal("user", LinkSource(file.Id));
        Assert.Empty(_tmdb.Searches);
        Assert.Empty(_tmdb.TitleFetches);
    }

    [Theory]
    [InlineData(UnavailableReason.Offline)]
    [InlineData(UnavailableReason.NoKey)]
    [InlineData(UnavailableReason.KeyRejected)]
    public async Task UserMatch_SurvivesARunThatStopsBeforeReachingIt(UnavailableReason reason)
    {
        _tmdb.Unavailable = reason;
        _lib.File(@"A\Lost.S01E01.mkv");
        _lib.File(@"B\Heat (1995).mkv");
        await Scan();
        var file = Row(@"B\Heat (1995).mkv");
        var titleId = _titles.Upsert(FilmTitle(111, "Chosen By Hand", 1990));
        _matches.SetMatch(file.Id, titleId, [], 1.0, "user");
        ResetToPending(file.Id);

        // The file in A stops the run, so the user's file in B is one of the remaining ones.
        await Run();

        Assert.Equal("offline", Row(@"A\Lost.S01E01.mkv").Status);
        Assert.Equal("matched", Row(@"B\Heat (1995).mkv").Status);
        Assert.Equal("user", LinkSource(file.Id));
        Assert.Equal("Chosen By Hand", LinkedTitleName(file.Id));
    }

    [Theory]
    [InlineData(UnavailableReason.Offline)]
    [InlineData(UnavailableReason.KeyRejected)]
    public async Task UserMatch_SurvivesARunThatStartsStopped(UnavailableReason reason)
    {
        _tmdb.Unavailable = reason;
        _networkUp = false;
        _lib.File(@"Heat (1995).mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        await Scan();
        await Run(); // learns that TMDB cannot answer, so the next run starts stopped
        var file = Row("Heat (1995).mkv");
        var titleId = _titles.Upsert(FilmTitle(111, "Chosen By Hand", 1990));
        _matches.SetMatch(file.Id, titleId, [], 1.0, "user");
        ResetToPending(file.Id);

        await Run();

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Equal("user", LinkSource(file.Id));
        Assert.Equal("Chosen By Hand", LinkedTitleName(file.Id));
    }

    [Fact]
    public async Task AutoWrites_NeverReplaceAUserLink()
    {
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        var file = Row("Heat (1995).mkv");
        var chosen = _titles.Upsert(FilmTitle(111, "Chosen By Hand", 1990));
        var other = _titles.Upsert(FilmTitle(949, "Heat", 1995));
        var provisional = _titles.UpsertProvisional("Heat", TitleKind.Movie, 1995);
        _matches.SetMatch(file.Id, chosen, [], 1.0, "user");

        Assert.False(_matches.SetMatch(file.Id, other, [], 0.9, "auto"));
        Assert.False(_matches.SetMatch(file.Id, other, [], 1.0, "rule"));
        Assert.False(_matches.SetMatch(file.Id, other, [], 1.0, "id_tag"));
        Assert.False(_matches.SetProvisional(file.Id, provisional));
        Assert.False(_matches.SetReview(file.Id, [FilmHit(949, "Heat", 1995)], provisional));

        Assert.Equal("user", LinkSource(file.Id));
        Assert.Equal("Chosen By Hand", LinkedTitleName(file.Id));
        Assert.Equal("matched", Scalar<string>("SELECT status FROM files WHERE id = @id", new { id = file.Id }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM review_candidates"));

        // The user can still choose again.
        Assert.True(_matches.SetMatch(file.Id, other, [], 1.0, "user"));
        Assert.Equal("Heat", LinkedTitleName(file.Id));
    }

    private void ResetToPending(int fileId)
    {
        using var conn = _db.Open();
        conn.Execute("UPDATE files SET status = 'pending' WHERE id = @fileId", new { fileId });
    }

    [Fact]
    public async Task ErrorInsideARun_IsLogged_NotThrown()
    {
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        _probe.Throw = true;

        await Run();

        Assert.Contains(_hub.Recent, e => e.Level == ActivityLevel.Error);
    }

    [Fact]
    public async Task RequestDuringARun_SchedulesOneMore()
    {
        KnowHeat();
        _lib.File(@"Heat (1995).mkv");
        await Scan();
        var gate = new TaskCompletionSource();
        _probe.Gate = gate.Task;

        var first = _service.RunPendingAsync(Ct);
        await Wait.UntilAsync(() => _probe.Paths.Count == 1);
        _lib.File(@"Heat (1995) 2.mkv");
        await Scan();
        var second = _service.RunPendingAsync(Ct);
        gate.SetResult();
        await Task.WhenAll(first, second);

        Assert.All(_files.ByFolder(_folder.Id), f => Assert.Equal("matched", f.Status));
    }

    [Fact]
    public async Task NotMedia_MarkedWhileTmdbIsAsked_IsKept()
    {
        KnowHeat();
        _lib.File("Heat (1995).mkv");
        await Scan();
        var id = Row("Heat (1995).mkv").Id;
        using var service = new IdentificationService(
            _db, new HookedProvider(_tmdb, () => _db.SetNotMedia(id)), _probe, _connectivity, _settings, _hub, _clock);

        await service.RunPendingAsync(Ct);

        Assert.Equal("not_media", Row("Heat (1995).mkv").Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_titles WHERE file_id = @id", new { id }));
    }

    [Fact]
    public async Task NotMedia_MarkedMidPass_IsKept_WhenTmdbGoesOffline()
    {
        _lib.File("Heat (1995).mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E02.mkv");
        await Scan();
        var lost = Row(@"Lost\Season 1\Lost.S01E02.mkv").Id;
        using var service = new IdentificationService(
            _db,
            new HookedProvider(_tmdb, () =>
            {
                _db.SetNotMedia(lost); // the user, while the pass asks TMDB about Heat
                throw new MetadataUnavailableException(UnavailableReason.Offline, "TMDB is unreachable.");
            }),
            _probe, _connectivity, _settings, _hub, _clock);

        await service.RunPendingAsync(Ct);

        Assert.Equal("not_media", Row(@"Lost\Season 1\Lost.S01E02.mkv").Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_titles WHERE file_id = @lost", new { lost }));
    }

    [Fact]
    public async Task MatchStore_AutomaticWrites_SkipANotMediaFile()
    {
        _lib.File("Heat (1995).mkv");
        await Scan();
        var id = Row("Heat (1995).mkv").Id;
        var title = _titles.UpsertProvisional("Heat", TitleKind.Movie, 1995);
        _db.SetNotMedia(id);

        Assert.False(_matches.SetMatch(id, title, [], 0.9, "auto"));
        Assert.False(_matches.SetProvisional(id, title));
        Assert.False(_matches.SetReview(id, [FilmHit(949, "Heat", 1995)]));
        _matches.RestoreMatched(id);

        Assert.Equal("not_media", Row("Heat (1995).mkv").Status);
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM file_titles WHERE file_id = @id", new { id }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM review_candidates WHERE file_id = @id", new { id }));
    }

    [Fact]
    public async Task DisabledFolder_IsNotIdentified()
    {
        KnowHeat();
        _lib.File("Heat (1995).mkv");
        await Scan();
        new FolderStore(_db, _clock).SetEnabled(_folder.Id, false);

        await Run();

        Assert.Empty(_tmdb.Searches);
        Assert.Equal("pending", Row("Heat (1995).mkv").Status);
        Assert.Equal(0, _hub.Current.PendingIdentification);
    }

    [Fact]
    public async Task FolderRemovedMidPass_SkipsItsFilesQuietly()
    {
        KnowHeat();
        _lib.File("Heat (1995).mkv");
        _lib.File("Heat 2 (1996).mkv");
        _lib.File("Heat 3 (1997).mkv");
        await Scan();
        using var service = new IdentificationService(
            _db, new HookedProvider(_tmdb, () => new ArchiveStore(_db).RemoveFolder(_folder.Id, archive: true)), _probe, _connectivity, _settings, _hub, _clock);

        await service.RunPendingAsync(Ct);

        Assert.DoesNotContain(_hub.Recent, e => e.Level == ActivityLevel.Error);
        Assert.Empty(_files.ByStatus("pending"));
        Assert.Equal(0, _hub.Current.PendingIdentification);
    }

    [Fact]
    public async Task FileWhosePathCannotBeResolvedMidPass_StillBringsThePendingCountToZero()
    {
        KnowHeat();
        _lib.File("Heat (1995).mkv");
        _lib.File("Heat 2 (1996).mkv");
        await Scan();
        using var other = new TempLibrary();
        var otherFolder = new FolderStore(_db, _clock).Add(other.Root);
        // The second file now belongs to another folder, but the pass still holds the row it read with the old
        // folder id, and that folder is gone: the file is active, yet its path can't be resolved.
        using var service = new IdentificationService(
            _db,
            new HookedProvider(_tmdb, () =>
            {
                using (var conn = _db.Open())
                    conn.Execute("UPDATE files SET folder_id = @other WHERE rel_path = 'Heat 2 (1996).mkv'", new { other = otherFolder.Id });
                new ArchiveStore(_db).RemoveFolder(_folder.Id, archive: true);
            }),
            _probe, _connectivity, _settings, _hub, _clock);

        await service.RunPendingAsync(Ct);

        Assert.Equal(0, _hub.Current.PendingIdentification);
    }

    [Fact]
    public async Task HiddenPlaceholder_ItsFileStaysHidden_OnceIdentified()
    {
        _lib.File("Heat (1995).mkv");
        var placeholder = await OfflineFirst();
        new OverrideStore(_db).SetHidden(TargetKind.Title, placeholder, true);
        var id = Row("Heat (1995).mkv").Id;

        await OnlineAgain(KnowHeat);

        Assert.Equal("matched", Row("Heat (1995).mkv").Status);
        Assert.Contains(new OverrideStore(_db).All(), o => o is { Kind: TargetKind.File, Hidden: true } && o.TargetId == id);
    }

    [Fact]
    public async Task RenamedPlaceholder_NameMovesToTheTitle_WhenAllItsFilesGoThere()
    {
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E02.mkv");
        var placeholder = await OfflineFirst();
        new OverrideStore(_db).SetDisplayName(TargetKind.Title, placeholder, "Lost (my copy)");

        await OnlineAgain(KnowLost);

        var show = _titles.ByTmdb(4607, TitleKind.Show)!;
        Assert.Contains(new OverrideStore(_db).All(),
            o => o.Kind == TargetKind.Title && o.TargetId == show.Id && o.DisplayName == "Lost (my copy)");
    }

    [Fact]
    public async Task RenamedPlaceholder_DoesNotReplaceTheTitlesOwnName()
    {
        _lib.File("Heat (1995).mkv");
        var placeholder = await OfflineFirst();
        new OverrideStore(_db).SetDisplayName(TargetKind.Title, placeholder, "Heat (placeholder)");
        var heat = _titles.Upsert(FilmTitle(949, "Heat", 1995));
        new OverrideStore(_db).SetDisplayName(TargetKind.Title, heat, "Heat (director's cut)");

        await OnlineAgain(KnowHeat);

        Assert.Contains(new OverrideStore(_db).All(),
            o => o.Kind == TargetKind.Title && o.TargetId == heat && o.DisplayName == "Heat (director's cut)");
    }

    [Fact]
    public async Task PlaceholderPoster_MovesToTheTitle_WhenAllItsFilesGoThere()
    {
        _lib.File("Heat (1995).mkv");
        var placeholder = await OfflineFirst();
        new OverrideStore(_db).SetPoster(placeholder, "/custom-1.png");

        await OnlineAgain(KnowHeat);

        var heat = _titles.ByTmdb(949, TitleKind.Movie)!;
        var carried = Assert.Single(new OverrideStore(_db).All(), o => o.Kind == TargetKind.Title && o.TargetId == heat.Id);
        Assert.Equal("/custom-1.png", carried.PosterPath);
        Assert.Null(carried.DisplayName);
    }

    [Fact]
    public async Task PlaceholderPoster_DoesNotReplaceTheTitlesOwnPoster()
    {
        _lib.File("Heat (1995).mkv");
        var placeholder = await OfflineFirst();
        new OverrideStore(_db).SetPoster(placeholder, "/custom-1.png");
        var heat = _titles.Upsert(FilmTitle(949, "Heat", 1995));
        new OverrideStore(_db).SetPoster(heat, "/mine.jpg");

        await OnlineAgain(KnowHeat);

        Assert.Contains(new OverrideStore(_db).All(),
            o => o.Kind == TargetKind.Title && o.TargetId == heat && o.PosterPath == "/mine.jpg");
    }

    [Fact]
    public async Task NewCopiesOfMissingFiles_KeepTheirProgress_AndAreLoggedOncePerRun()
    {
        KnowLost();
        _lib.File(@"Lost\Season 1\Lost.S01E01.720p.mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E02.720p.mkv");
        await Scan();
        await Run();
        var first = Row(@"Lost\Season 1\Lost.S01E01.720p.mkv").Id;
        using (var conn = _db.Open())
            conn.Execute("INSERT INTO progress(user_id, file_id, position_s, duration_s, watched) VALUES (1, @first, 0, 2400, 1)", new { first });

        _lib.Delete(@"Lost\Season 1\Lost.S01E01.720p.mkv");
        _lib.Delete(@"Lost\Season 1\Lost.S01E02.720p.mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E01.1080p.mkv", TempLibrary.DefaultSize + 1);
        _lib.File(@"Lost\Season 1\Lost.S01E02.1080p.mkv", TempLibrary.DefaultSize + 2);
        await Scan();
        await Run();

        Assert.Equal(2, _files.ByFolder(_folder.Id).Count);
        var copy = Row(@"Lost\Season 1\Lost.S01E01.1080p.mkv").Id;
        Assert.Equal(1, Scalar<int>("SELECT watched FROM progress WHERE file_id = @copy", new { copy }));
        var entry = Assert.Single(_hub.Recent, e => e.Message.Contains("took the place"));
        Assert.Equal("2 new copies took the place of missing files", entry.Message);
    }

    private void Archive(int titleId, string at = "2026-01-01T00:00:00.0000000Z")
    {
        using var conn = _db.Open();
        conn.Execute("UPDATE titles SET archived_at = @at WHERE id = @titleId", new { titleId, at });
    }

    private bool IsArchived(int titleId) =>
        Scalar<int>("SELECT archived_at IS NOT NULL FROM titles WHERE id = @titleId", new { titleId }) != 0;

    [Fact]
    public async Task ArchivedTitles_AreReportedOncePerRun_WhenFilesBringThemBack()
    {
        KnowLost();
        var lost = _titles.Upsert(ShowTitle(4607, "Lost", 2004, 1, 2));
        Archive(lost);
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E02.mkv");
        await Scan();
        var reports = new List<IReadOnlyList<int>>();
        _service.TitlesReturned += reports.Add;

        await Run();
        await Run();

        Assert.False(IsArchived(lost));
        Assert.Equal([lost], Assert.Single(reports));
    }

    [Fact]
    public async Task ArchivedHomeVideo_IsTheSameTitle_WhenItsFileComesBack()
    {
        _lib.File("Our wedding.mkv");
        var wedding = _titles.UpsertProvisional("Our wedding", TitleKind.Movie, null);
        var other = _titles.UpsertProvisional("Our holiday", TitleKind.Movie, null);
        Archive(wedding);
        Archive(other);
        await Scan();

        await Run();

        var file = Row("Our wedding.mkv").Id;
        Assert.Equal(wedding, _matches.TitleOf(file));
        Assert.Equal((true, true), (IsArchived(wedding), IsArchived(other))); // it waits in Needs review

        _matches.KeepReviewTitle(file, null, null);

        Assert.Equal((false, true), (IsArchived(wedding), IsArchived(other)));
    }

    [Fact]
    public async Task PlaceholderShowMarkedWatched_HandsTheMarkToTheShow_AndGoes()
    {
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        var placeholder = await OfflineFirst();
        new ProgressStore(_db, _clock).SetShowWatched(1, placeholder, true);

        await OnlineAgain(KnowLost);

        Assert.Equal("Lost", Scalar<string>("SELECT t.name FROM title_watched w JOIN titles t ON t.id = w.title_id WHERE t.tmdb_id = 4607"));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM titles WHERE tmdb_id IS NULL"));
    }

    /// <summary>Scans and runs offline, so every file lands on one placeholder title. Returns its id.</summary>
    private async Task<int> OfflineFirst()
    {
        _tmdb.Unavailable = UnavailableReason.Offline;
        _networkUp = false;
        await Scan();
        await Run();
        return Scalar<int>("SELECT id FROM titles WHERE tmdb_id IS NULL");
    }

    private async Task OnlineAgain(Action know)
    {
        _tmdb.Unavailable = null;
        _networkUp = true;
        know();
        await Wait.UntilAsync(() => _connectivity.IsOnline);
        await Run();
    }

    /// <summary>Runs <c>onFirstCall</c> once, before the first search reaches the inner provider.</summary>
    private sealed class HookedProvider(IMetadataProvider inner, Action onFirstCall) : IMetadataProvider
    {
        private int _called;

        private void Hook()
        {
            if (Interlocked.Exchange(ref _called, 1) == 0) onFirstCall();
        }

        public Task<IReadOnlyList<SearchCandidate>> SearchAsync(string title, int? year, TitleKind kind, CancellationToken ct)
        {
            Hook();
            return inner.SearchAsync(title, year, kind, ct);
        }

        public Task<IReadOnlyList<SearchCandidate>> SearchAnyAsync(string query, CancellationToken ct)
        {
            Hook();
            return inner.SearchAnyAsync(query, ct);
        }

        public Task<(int TmdbId, TitleKind Kind)?> FindByImdbIdAsync(string imdbId, CancellationToken ct)
        {
            Hook();
            return inner.FindByImdbIdAsync(imdbId, ct);
        }

        public Task<TitleDetails> GetTitleAsync(int tmdbId, TitleKind kind, CancellationToken ct) => inner.GetTitleAsync(tmdbId, kind, ct);

        public Task<SeasonDetails> GetSeasonAsync(int showTmdbId, int season, CancellationToken ct) => inner.GetSeasonAsync(showTmdbId, season, ct);
    }

    private sealed class StubProbe : IFileProbe
    {
        private readonly object _gate = new();
        private readonly List<string> _paths = [];

        public double? Result { get; set; } = 5400;

        /// <summary>The tags every file has. Null reads no file at all, as without ffprobe.</summary>
        public FileTags? Tags { get; set; } = FileTags.None;

        public bool Throw { get; set; }

        public Task? Gate { get; set; }

        public List<string> Paths
        {
            get { lock (_gate) return [.. _paths]; }
        }

        public async Task<FileProbe?> ProbeAsync(string path, CancellationToken ct)
        {
            lock (_gate) _paths.Add(path);
            if (Throw) throw new InvalidOperationException("probe broke");
            if (Gate is { } gate) await gate;
            return Tags is { } tags ? new FileProbe(Result, tags) : null;
        }

        public Task<byte[]?> ReadCoverAsync(string path, int stream, CancellationToken ct) => Task.FromResult<byte[]?>(null);
    }

    private void KnowFuturama()
    {
        _tmdb.OnSearch("Futurama", null, TitleKind.Show, ShowHit(615, "Futurama", 1999))
            .OnTitle(ShowTitle(615, "Futurama", 1999, 0, 1))
            .OnSeason(615, Season(0, "Bender's Big Score", "The Beast with a Billion Backs"))
            .OnSeason(615, Season(1, "Space Pilot 3000", "The Series Has Landed"));
    }

    private string? EpisodeOf(string relPath) => Scalar<string?>(
        """
        SELECT e.season || 'x' || e.number || COALESCE(' part ' || fe.part, '')
        FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE fe.file_id = @id
        """,
        new { id = Row(relPath).Id });

    [Theory]
    [InlineData(@"Futurama\Bender's Big Score (2007).mkv", "0x1")]
    [InlineData(@"Futurama\Movies\Futurama - The Beast with a Billion Backs.mkv", "0x2")]
    [InlineData(@"Futurama\Movies\Bender's Big Score Part 3.mkv", "0x1 part 3")]
    public async Task FilmInAShowsFolder_LinksToTheShowsSpecial(string film, string episode)
    {
        KnowFuturama();
        _lib.File(film);
        _lib.File(@"Futurama\Season 1\Futurama.S01E01.mkv");
        await Scan();

        await Run();

        Assert.Equal("matched", Row(film).Status);
        Assert.Equal("Futurama", LinkedTitleName(Row(film).Id));
        Assert.Equal(episode, EpisodeOf(film));
        Assert.DoesNotContain(_tmdb.Searches, s => s.Kind == TitleKind.Movie);
    }

    [Fact]
    public async Task FilmInAShowsFolder_ThatIsNoSpecial_StaysAFilm()
    {
        KnowFuturama();
        KnowHeat();
        _lib.File(@"Futurama\Heat (1995).mkv");
        _lib.File(@"Futurama\Season 1\Futurama.S01E01.mkv");
        await Scan();

        await Run();

        Assert.Equal("Heat", LinkedTitleName(Row(@"Futurama\Heat (1995).mkv").Id));
    }

    [Fact]
    public async Task FilmBesideTwoShows_StaysAFilm()
    {
        KnowFuturama();
        KnowLost();
        _tmdb.OnSearch("Bender's Big Score", 2007, TitleKind.Movie, FilmHit(7249, "Futurama: Bender's Big Score", 2007))
            .OnTitle(FilmTitle(7249, "Futurama: Bender's Big Score", 2007));
        _lib.File(@"Bender's Big Score (2007).mkv");
        _lib.File(@"Futurama\Season 1\Futurama.S01E01.mkv");
        _lib.File(@"Lost\Season 1\Lost.S01E01.mkv");
        await Scan();

        await Run();

        Assert.Equal("Futurama: Bender's Big Score", LinkedTitleName(Row(@"Bender's Big Score (2007).mkv").Id));
    }
}
