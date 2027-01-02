using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

/// <summary>
/// What keeps the user's own data when files change, and what lets every state be put right by hand: a new copy of a
/// missing file, a placeholder's edits, hides that can be undone, "not a movie or show" taken back, missing files removed.
/// </summary>
public sealed class LibraryRepairTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly TempLibrary _other = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-repair-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly FakeMetadataProvider _tmdb = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly FolderStore _folders;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly OverrideStore _overrides;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LibraryFolder _second;
    private readonly LocalLibrary _library;
    private int _changed;

    public LibraryRepairTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _folders = new FolderStore(_db, _clock);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db);
        _overrides = new OverrideStore(_db);
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = _folders.Add(_lib.Root);
        _second = _folders.Add(_other.Root);
        _library = new LocalLibrary(_db, _tmdb, _ => RecycleResult.Recycled, _clock, _ => DriveType.Fixed);
        _library.Changed += () => _changed++;
    }

    public void Dispose()
    {
        // Pooled connections keep the file locked on Windows.
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
        _other.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private async Task<ScanResult> Scan()
    {
        var result = await _scanner.ScanAsync(_folder, Ct);
        _library.RecordScan(_folder.Id, result);
        return result;
    }

    private async Task<ScanResult> ScanSecond()
    {
        var result = await _scanner.ScanAsync(_second, Ct);
        _library.RecordScan(_second.Id, result);
        return result;
    }

    private MediaFileRow Row(string relPath) => _files.ByFolder(_folder.Id).Single(r => r.RelPath == relPath);

    private int Show(string name, int tmdbId, int episodes)
    {
        var id = _titles.Upsert(new TitleDetails(tmdbId, TitleKind.Show, name, 2015, null, null, 8.5, $"/{tmdbId}.jpg", 45, [1]));
        _titles.UpsertEpisodes(id, new SeasonDetails(
            1, Enumerable.Range(1, episodes).Select(n => new EpisodeDetails(1, n, $"Episode {n}", 45, null)).ToList()));
        return id;
    }

    private int Movie(string name, int tmdbId) =>
        _titles.Upsert(new TitleDetails(tmdbId, TitleKind.Movie, name, 2020, null, null, 7.0, $"/{tmdbId}.jpg", 100, []));

    /// <summary>Creates the file in the first folder, scans, and returns its row id.</summary>
    private async Task<int> Scanned(string relPath, long size = 4096)
    {
        _lib.File(relPath, size);
        await Scan();
        return Row(relPath).Id;
    }

    private IReadOnlyList<int> Episodes(int titleId, params int[] numbers) =>
        _titles.EpisodeIds(titleId, numbers.Select(n => (1, n)));

    private void Played(int fileId, bool watched, int userId = 1) => Sql(
        "INSERT INTO progress(user_id, file_id, position_s, duration_s, watched, last_played) VALUES (@userId, @fileId, 300, 2400, @watched, '2026-10-27T10:00:00.0000000Z')",
        new { userId, fileId, watched = watched ? 1 : 0 });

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

    private bool Exists(int fileId) => _files.Get(fileId) is not null;

    // ---- A new copy takes the place of a missing file ----

    [Fact]
    public async Task NewCopyOfAMissingEpisode_TakesItsProgressHandMatchAndHide_AndTheOldRowGoes()
    {
        var show = Show("Lost", 4607, 2);
        var old = await Scanned(@"Lost\Lost.S01E01.720p.mkv");
        _matches.SetUserMatch(old, show, Episodes(show, 1), null);
        Played(old, watched: true);
        _overrides.SetHidden(TargetKind.File, old, true);
        _overrides.SetDisplayName(TargetKind.File, old, "The pilot");

        _lib.Delete(@"Lost\Lost.S01E01.720p.mkv");
        var copy = await Scanned(@"Lost\Lost.S01E01.1080p.mkv", 8192);
        Assert.True(_files.Get(old)!.Missing);

        Assert.True(_matches.SetMatch(copy, show, Episodes(show, 1), 0.9, "auto", out var replaced));

        Assert.Equal(1, replaced);
        Assert.False(Exists(old));
        Assert.Equal(1, Scalar<int>("SELECT watched FROM progress WHERE file_id = @copy", new { copy }));
        Assert.Equal("user", Scalar<string>("SELECT source FROM file_titles WHERE file_id = @copy", new { copy }));
        Assert.Contains(_overrides.All(), o => o is { Kind: TargetKind.File, Hidden: true, DisplayName: "The pilot" } && o.TargetId == copy);
        Assert.DoesNotContain(_overrides.All(), o => o.Kind == TargetKind.File && o.TargetId == old);
    }

    [Fact]
    public async Task NewCopyOfAMissingEpisode_TakesItsPlace_AndTheEpisodeStaysWatched()
    {
        var show = Show("Lost", 4607, 2);
        var old = await Scanned(@"Lost\Lost.S01E01.720p.mkv");
        _matches.SetMatch(old, show, Episodes(show, 1), 0.9, "auto");
        var progress = new ProgressStore(_db, _clock);
        progress.SetWatched(1, old, true);
        _lib.Delete(@"Lost\Lost.S01E01.720p.mkv");
        var copy = await Scanned(@"Lost\Lost.S01E01.1080p.mkv", 8192);

        Assert.True(_matches.SetMatch(copy, show, Episodes(show, 1), 0.9, "auto", out var replaced));

        Assert.Equal(1, replaced);
        Assert.False(Exists(old));
        Assert.Equal(Episodes(show, 1), progress.WatchedEpisodeIds(1));
    }

    [Fact]
    public async Task NewCopy_KeepsItsOwnProgress()
    {
        var movie = Movie("Heat", 949);
        var old = await Scanned(@"Heat.720p.mkv");
        _matches.SetMatch(old, movie, [], 1, "auto");
        Played(old, watched: true);
        _lib.Delete(@"Heat.720p.mkv");
        var copy = await Scanned(@"Heat.1080p.mkv", 8192);
        Played(copy, watched: false);

        _matches.SetMatch(copy, movie, [], 1, "auto", out var replaced);

        Assert.Equal(1, replaced);
        Assert.Equal(0, Scalar<int>("SELECT watched FROM progress WHERE file_id = @copy", new { copy }));
    }

    [Fact]
    public async Task NewCopy_TakesEveryViewersProgress()
    {
        var anna = Scalar<int>(
            "INSERT INTO users(name, role, created_at) VALUES ('Anna', 'viewer', '2026-01-01T00:00:00Z') RETURNING id");
        var movie = Movie("Heat", 949);
        var old = await Scanned(@"Heat.720p.mkv");
        _matches.SetMatch(old, movie, [], 1, "auto");
        Played(old, watched: true);
        Played(old, watched: false, anna);
        _lib.Delete(@"Heat.720p.mkv");
        var copy = await Scanned(@"Heat.1080p.mkv", 8192);

        _matches.SetMatch(copy, movie, [], 1, "auto");

        Assert.Equal(2, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @copy", new { copy }));
    }

    [Fact]
    public async Task SecondVersionOfAnEpisode_IsNeverMerged_WhileBothAreOnDisk()
    {
        var show = Show("Lost", 4607, 2);
        var first = await Scanned(@"Lost\Lost.S01E01.720p.mkv");
        _matches.SetMatch(first, show, Episodes(show, 1), 1, "auto");
        Played(first, watched: true);
        var second = await Scanned(@"Lost\Lost.S01E01.1080p.mkv", 8192);

        _matches.SetMatch(second, show, Episodes(show, 1), 1, "auto", out var replaced);

        Assert.Equal(0, replaced);
        Assert.True(Exists(first));
        Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @first", new { first }));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @second", new { second }));
    }

    [Fact]
    public async Task MissingRowWhoseFileIsBack_IsNotReplaced()
    {
        var movie = Movie("Heat", 949);
        var old = await Scanned(@"Heat.720p.mkv");
        _matches.SetMatch(old, movie, [], 1, "auto");
        Played(old, watched: true);
        // The row still says missing, but the file is there: both copies are on disk.
        Sql("UPDATE files SET missing = 1 WHERE id = @old", new { old });
        var copy = await ScannedKeepingMissing(@"Heat.1080p.mkv", old);

        _matches.SetMatch(copy, movie, [], 1, "auto", out var replaced);

        Assert.Equal(0, replaced);
        Assert.True(Exists(old));
    }

    private async Task<int> ScannedKeepingMissing(string relPath, int missingId)
    {
        var id = await Scanned(relPath, 8192);
        Sql("UPDATE files SET missing = 1 WHERE id = @missingId", new { missingId });
        return id;
    }

    [Fact]
    public async Task MissingRowOfAnUnavailableFolder_IsNeverReplaced()
    {
        var movie = Movie("Heat", 949);
        var old = await Scanned(@"Heat.720p.mkv");
        _matches.SetMatch(old, movie, [], 1, "auto");
        Played(old, watched: true);

        // The first folder's drive is unplugged. A better copy arrives in the second folder.
        var unplugged = _lib.Root + "-unplugged";
        Directory.Move(_lib.Root, unplugged);
        try
        {
            Assert.True((await Scan()).FolderUnavailable);
            _other.File(@"Heat.1080p.mkv", 8192);
            await ScanSecond();
            var copy = _files.ByFolder(_second.Id).Single().Id;

            _matches.SetMatch(copy, movie, [], 1, "auto", out var replaced);

            Assert.Equal(0, replaced);
            Assert.True(Exists(old));
            Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @old", new { old }));
            Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM progress WHERE file_id = @copy", new { copy }));
        }
        finally
        {
            Directory.Move(unplugged, _lib.Root);
        }
    }

    [Fact]
    public async Task NewFileOfAnotherEpisode_ReplacesNothing()
    {
        var show = Show("Lost", 4607, 3);
        var old = await Scanned(@"Lost\Lost.S01E01E02.mkv");
        _matches.SetMatch(old, show, Episodes(show, 1, 2), 1, "auto");
        _lib.Delete(@"Lost\Lost.S01E01E02.mkv");
        var one = await Scanned(@"Lost\Lost.S01E01.mkv", 8192);
        var three = await Scanned(@"Lost\Lost.S01E03.mkv", 8192);

        _matches.SetMatch(one, show, Episodes(show, 1), 1, "auto", out var forPart);
        _matches.SetMatch(three, show, Episodes(show, 3), 1, "auto", out var forOther);

        Assert.Equal(0, forPart);
        Assert.Equal(0, forOther);
        Assert.True(Exists(old));
    }

    [Fact]
    public async Task ShowFileWithNoEpisode_ReplacesNothing()
    {
        var show = Show("Lost", 4607, 2);
        var old = await Scanned(@"Lost\Lost.extras.one.mkv");
        _matches.SetMatch(old, show, [], 1, "auto");
        _lib.Delete(@"Lost\Lost.extras.one.mkv");
        var other = await Scanned(@"Lost\Lost.extras.two.mkv", 8192);

        _matches.SetMatch(other, show, [], 1, "auto", out var replaced);

        Assert.Equal(0, replaced);
        Assert.True(Exists(old));
    }

    [Fact]
    public async Task FilesOnAPlaceholderTitle_AreNeverMerged()
    {
        var placeholder = _titles.UpsertProvisional("Holiday", TitleKind.Movie, null);
        var old = await Scanned(@"Holiday.2019.mkv");
        _matches.SetUserMatch(old, placeholder, [], null);
        _lib.Delete(@"Holiday.2019.mkv");
        var other = await Scanned(@"Holiday.2021.mkv", 8192);

        _matches.SetMatch(other, placeholder, [], 1, "user", out var replaced);

        Assert.Equal(0, replaced);
        Assert.True(Exists(old));
    }

    // ---- A placeholder's name and poster, fixed by hand ----

    [Fact]
    public async Task FixMatch_CarriesThePlaceholdersNameAndPoster_OnceItsLastFileLeaves()
    {
        _tmdb.OnTitle(new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, 8, "/heat.jpg", 170, []));
        var first = await Scanned(@"heat cd1.mkv");
        var second = await Scanned(@"heat cd2.mkv");
        var placeholder = _titles.UpsertProvisional("heat", TitleKind.Movie, null);
        _matches.SetProvisional(first, placeholder);
        _matches.SetProvisional(second, placeholder);
        _overrides.SetDisplayName(TargetKind.Title, placeholder, "Heat (my cut)");
        _overrides.SetPoster(placeholder, "/custom-1.png");

        await _library.FixMatchAsync(first, 949, TitleKind.Movie, Ct);
        var heat = _titles.ByTmdb(949, TitleKind.Movie)!.Id;
        Assert.DoesNotContain(_overrides.All(), o => o.Kind == TargetKind.Title && o.TargetId == heat);

        await _library.FixMatchAsync(second, 949, TitleKind.Movie, Ct);

        var carried = Assert.Single(_overrides.All(), o => o.Kind == TargetKind.Title && o.TargetId == heat);
        Assert.Equal("Heat (my cut)", carried.DisplayName);
        Assert.Equal("/custom-1.png", carried.PosterPath);
        Assert.Equal("/custom-1.png", _library.Poster(heat)!.Path);
        // The picture has one owner now.
        Assert.DoesNotContain(_overrides.All(), o => o.TargetId == placeholder && o.PosterPath is not null);
    }

    [Fact]
    public async Task FixMatch_LeavesTheNameAndPosterTheTitleAlreadyHas()
    {
        _tmdb.OnTitle(new TitleDetails(949, TitleKind.Movie, "Heat", 1995, null, null, 8, "/heat.jpg", 170, []));
        var heat = Movie("Heat", 949);
        _overrides.SetDisplayName(TargetKind.Title, heat, "Heat (director's cut)");
        _overrides.SetPoster(heat, "/mine.jpg");
        var file = await Scanned(@"heat.mkv");
        var placeholder = _titles.UpsertProvisional("heat", TitleKind.Movie, null);
        _matches.SetProvisional(file, placeholder);
        _overrides.SetDisplayName(TargetKind.Title, placeholder, "Placeholder name");
        _overrides.SetPoster(placeholder, "/custom-1.png");

        await _library.FixMatchAsync(file, 949, TitleKind.Movie, Ct);

        var kept = Assert.Single(_overrides.All(), o => o.Kind == TargetKind.Title && o.TargetId == heat);
        Assert.Equal("Heat (director's cut)", kept.DisplayName);
        Assert.Equal("/mine.jpg", kept.PosterPath);
    }

    // ---- A hide carried over from a placeholder can be undone ----

    [Fact]
    public async Task ShowingATitle_AlsoShowsItsFilesHiddenOneByOne()
    {
        var movie = Movie("Heat", 949);
        var file = await Scanned(@"heat.mkv");
        var placeholder = _titles.UpsertProvisional("heat", TitleKind.Movie, null);
        _matches.SetProvisional(file, placeholder);
        _overrides.SetHidden(TargetKind.Title, placeholder, true);
        _matches.SetMatch(file, movie, [], 1, "auto");

        var card = Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true));
        Assert.True(card.Hidden);
        Assert.False(card.State!.HiddenByEdit);
        Assert.True(card.State.HiddenFiles);

        _library.SetTitlesHidden([movie], false);

        card = Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: false));
        Assert.False(card.Hidden);
        Assert.False(card.State!.HiddenFiles);
        Assert.DoesNotContain(_overrides.All(), o => o.Kind == TargetKind.File);
    }

    [Fact]
    public async Task ShowingAnEpisodeOrASeason_AlsoShowsItsFiles_AndKeepsTheirNames()
    {
        var show = Show("Lost", 4607, 3);
        var e1 = await Scanned(@"Lost\Lost.S01E01.mkv");
        var e2 = await Scanned(@"Lost\Lost.S01E02.mkv");
        var e3 = await Scanned(@"Lost\Lost.S01E03.mkv");
        _matches.SetMatch(e1, show, Episodes(show, 1), 1, "auto");
        _matches.SetMatch(e2, show, Episodes(show, 2), 1, "auto");
        _matches.SetMatch(e3, show, Episodes(show, 3), 1, "auto");
        foreach (var file in new[] { e1, e2, e3 }) _overrides.SetHidden(TargetKind.File, file, true);
        _overrides.SetDisplayName(TargetKind.File, e1, "Pilot file");

        _library.SetHidden(TargetKind.Episode, Episodes(show, 1)[0], false);

        var rows = _library.Title(show)!.Seasons[0].Episodes;
        Assert.False(rows[0].Hidden);
        Assert.True(rows[1].Hidden);
        Assert.Contains(_overrides.All(), o => o is { Kind: TargetKind.File, DisplayName: "Pilot file", Hidden: false } && o.TargetId == e1);

        _library.SetHidden(TargetKind.Season, LibraryIds.Season(show, 1), false);

        Assert.All(_library.Title(show)!.Seasons[0].Episodes, r => Assert.False(r.Hidden));
    }

    [Fact]
    public async Task HidingATitle_LeavesItsFilesOwnHidesAlone()
    {
        var movie = Movie("Heat", 949);
        var file = await Scanned(@"heat.mkv");
        _matches.SetMatch(file, movie, [], 1, "auto");
        _overrides.SetHidden(TargetKind.File, file, true);

        _library.SetHidden(TargetKind.Title, movie, true);

        Assert.Contains(_overrides.All(), o => o is { Kind: TargetKind.File, Hidden: true } && o.TargetId == file);
    }

    // ---- "Not a movie or show" can be taken back ----

    [Fact]
    public async Task NotMediaFiles_AreListedWithTheirFolder_AndRestoreSendsThemBackToIdentification()
    {
        var movie = Movie("Heat", 949);
        var file = await Scanned(@"Extras\bonus.mkv");
        _matches.SetMatch(file, movie, [], 1, "auto");
        _library.SetAside([file], other: false);

        var folder = _library.Folders().Single(f => f.Id == _folder.Id);
        Assert.Equal([new NotMediaFile(file, @"Extras\bonus.mkv")], folder.NotMedia);
        Assert.Empty(_library.Folders().Single(f => f.Id == _second.Id).NotMedia!);

        var before = _changed;
        _library.AddBack([file]);

        Assert.Equal("pending", _files.Get(file)!.Status);
        Assert.Empty(_library.Folders().Single(f => f.Id == _folder.Id).NotMedia!);
        Assert.Equal(before + 1, _changed);
        Assert.Contains(_files.ByStatusInEnabledFolders("pending"), f => f.Id == file);
    }

    [Fact]
    public async Task AddBack_LeavesAFileThatIsNotMarkedAlone()
    {
        var movie = Movie("Heat", 949);
        var file = await Scanned(@"heat.mkv");
        _matches.SetMatch(file, movie, [], 1, "auto");

        _library.AddBack([file]);

        Assert.Equal("matched", _files.Get(file)!.Status);
    }

    // ---- Missing files can be removed ----

    [Fact]
    public async Task RemoveMissing_TakesTheGoneFilesOfATitle_WithTheirProgress()
    {
        var movie = Movie("Heat", 949);
        var file = await Scanned(@"heat.mkv");
        _matches.SetMatch(file, movie, [], 1, "auto");
        Played(file, watched: true);
        _overrides.SetHidden(TargetKind.File, file, true);
        _lib.Delete(@"heat.mkv");
        await Scan();

        var card = Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true));
        Assert.True(card.Missing);
        Assert.True(card.State!.CanRemoveMissing);
        Assert.True(_library.Title(movie)!.CanRemoveMissing);
        Assert.True(_library.Title(movie)!.Files[0].CanRemove);

        Assert.Equal(1, _library.RemoveMissing(TargetKind.Title, movie));

        Assert.False(Exists(file));
        Assert.Empty(_library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM progress"));
        Assert.DoesNotContain(_overrides.All(), o => o.Kind == TargetKind.File);
    }

    [Fact]
    public async Task RemoveMissing_ForAnEpisode_TakesEveryMissingVersion_AndLeavesTheRest()
    {
        var show = Show("Lost", 4607, 2);
        var a = await Scanned(@"Lost\Lost.S01E01.720p.mkv");
        var b = await Scanned(@"Lost\Lost.S01E01.1080p.mkv", 8192);
        var two = await Scanned(@"Lost\Lost.S01E02.mkv");
        _matches.SetMatch(a, show, Episodes(show, 1), 1, "auto");
        _matches.SetMatch(b, show, Episodes(show, 1), 1, "auto");
        _matches.SetMatch(two, show, Episodes(show, 2), 1, "auto");
        _lib.Delete(@"Lost\Lost.S01E01.720p.mkv");
        _lib.Delete(@"Lost\Lost.S01E01.1080p.mkv");
        await Scan();

        var rows = _library.Title(show)!.Seasons[0].Episodes;
        Assert.True(rows[0].CanRemove);
        Assert.False(rows[1].CanRemove);
        Assert.False(_library.Title(show)!.CanRemoveMissing);

        Assert.Equal(2, _library.RemoveMissing(TargetKind.Episode, rows[0].EpisodeId));

        Assert.False(Exists(a));
        Assert.False(Exists(b));
        Assert.True(Exists(two));
    }

    [Fact]
    public async Task RemoveMissing_KeepsFilesOfAnUnavailableFolder_AndIsNotOffered()
    {
        var movie = Movie("Heat", 949);
        var file = await Scanned(@"heat.mkv");
        _matches.SetMatch(file, movie, [], 1, "auto");
        Played(file, watched: true);

        var unplugged = _lib.Root + "-unplugged";
        Directory.Move(_lib.Root, unplugged);
        try
        {
            Assert.True((await Scan()).FolderUnavailable);

            var card = Assert.Single(_library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true));
            Assert.True(card.Missing);
            Assert.False(card.State!.CanRemoveMissing);
            Assert.False(_library.Title(movie)!.CanRemoveMissing);
            Assert.False(_library.Title(movie)!.Files[0].CanRemove);

            Assert.Equal(0, _library.RemoveMissing(TargetKind.Title, movie));
            Assert.Equal(0, _library.RemoveMissing(TargetKind.File, file));

            Assert.True(Exists(file));
            Assert.Equal(1, Scalar<int>("SELECT COUNT(*) FROM progress"));
        }
        finally
        {
            Directory.Move(unplugged, _lib.Root);
        }
    }

    [Fact]
    public async Task RemoveMissing_KeepsAFileThatIsBackOnDisk()
    {
        var movie = Movie("Heat", 949);
        var file = await Scanned(@"heat.mkv");
        _matches.SetMatch(file, movie, [], 1, "auto");
        // The row says missing. The file returned since the last scan.
        Sql("UPDATE files SET missing = 1 WHERE id = @file", new { file });

        Assert.Equal(0, _library.RemoveMissing(TargetKind.Title, movie));

        Assert.True(Exists(file));
    }

    [Fact]
    public async Task RemoveMissing_LeavesFilesThatAreOnDisk()
    {
        var show = Show("Lost", 4607, 2);
        var gone = await Scanned(@"Lost\Lost.S01E01.mkv");
        var here = await Scanned(@"Lost\Lost.S01E02.mkv");
        _matches.SetMatch(gone, show, Episodes(show, 1), 1, "auto");
        _matches.SetMatch(here, show, Episodes(show, 2), 1, "auto");
        _lib.Delete(@"Lost\Lost.S01E01.mkv");
        await Scan();

        Assert.Equal(1, _library.RemoveMissing(TargetKind.Title, show));

        Assert.False(Exists(gone));
        Assert.True(Exists(here));
    }

    // ---- Every file of a title ----

    [Fact]
    public async Task FileIdsOf_NamesEveryVersionAndMissingFile_NotOnlyTheOnesTheTitlePageLists()
    {
        var show = Show("Lost", 4607, 2);
        var a = await Scanned(@"Lost\Lost.S01E01.720p.mkv");
        var b = await Scanned(@"Lost\Lost.S01E01.1080p.mkv", 8192);
        var gone = await Scanned(@"Lost\Lost.S01E01.old.mkv", 2048);
        var loose = await Scanned(@"Lost\Lost.extras.mkv");
        var notMedia = await Scanned(@"Lost\Lost.S01E02.junk.mkv");
        foreach (var file in new[] { a, b, gone, notMedia }) _matches.SetMatch(file, show, Episodes(show, 1), 1, "auto");
        _matches.SetMatch(loose, show, [], 1, "auto");
        _library.SetAside([notMedia], other: false);
        _lib.Delete(@"Lost\Lost.S01E01.old.mkv");
        await Scan();

        var listed = _library.Title(show)!;
        Assert.Single(listed.Seasons[0].Episodes, e => e.FileId is not null);

        Assert.Equal(new[] { a, b, gone, loose }.Order(), _library.FileIdsOf(show).Order());
    }

    [Fact]
    public async Task FilePaths_GivesEachFilesPathOnDisk_MissingOnesToo()
    {
        var a = await Scanned(@"Lost\Lost.S01E01.mkv");
        var gone = await Scanned(@"Lost\Lost.S01E02.mkv");
        _lib.Delete(@"Lost\Lost.S01E02.mkv");
        await Scan();

        Assert.Equal(
            new[] { Path.Combine(_lib.Root, @"Lost\Lost.S01E01.mkv"), Path.Combine(_lib.Root, @"Lost\Lost.S01E02.mkv") },
            _library.FilePaths([a, gone, a, 999_999]));
    }
}
