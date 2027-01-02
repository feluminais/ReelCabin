using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Library;

/// <summary>How a title gets into the Archive and out of it, and above all what never puts one there.</summary>
public sealed class ArchiveTests : IDisposable
{
    private readonly TempLibrary _lib = new();
    private readonly TempLibrary _other = new();
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-archive-" + Guid.NewGuid().ToString("N"));
    private readonly FakeClock _clock = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly FolderStore _folders;
    private readonly TitleStore _titles;
    private readonly MatchStore _matches;
    private readonly OverrideStore _overrides;
    private readonly CollectionStore _collections;
    private readonly WatchlistStore _watchlist;
    private readonly LibraryScanner _scanner;
    private readonly LibraryFolder _folder;
    private readonly LibraryFolder _second;
    private readonly LocalLibrary _library;
    private readonly CustomPosters _posters;
    private readonly List<ArchiveMove> _moves = [];
    private DriveType _driveType = DriveType.Fixed;
    private string? _drive = "0000AAAA";
    private bool _archives = true;

    public ArchiveTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _folders = new FolderStore(_db, _clock);
        _titles = new TitleStore(_db, _clock);
        _matches = new MatchStore(_db, _clock);
        _overrides = new OverrideStore(_db);
        _collections = new CollectionStore(_db);
        _watchlist = new WatchlistStore(_db, _clock);
        _posters = new CustomPosters(Path.Combine(_dir, "posters"));
        _scanner = new LibraryScanner(_db, new ActivityHub(_clock), _clock);
        _folder = _folders.Add(_lib.Root);
        _second = _folders.Add(_other.Root);
        _library = new LocalLibrary(
            _db, new FakeMetadataProvider(), Recycle, _clock, _ => _driveType, posters: _posters, archiveDeleted: () => _archives)
        {
            DriveOf = _ => _drive,
        };
        _library.TitlesMoved += _moves.Add;
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
        _lib.Dispose();
        _other.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static RecycleResult Recycle(string path)
    {
        File.Delete(path);
        return RecycleResult.Recycled;
    }

    private async Task Scan(params LibraryFolder[] folders)
    {
        _clock.Advance(TimeSpan.FromMinutes(1));
        foreach (var folder in folders.Length > 0 ? folders : [_folder, _second])
            _library.RecordScan(folder.Id, await _scanner.ScanAsync(folder, Ct));
    }

    /// <summary>What the app does once files changed: every folder is scanned, then what is gone is settled.</summary>
    private async Task Pass()
    {
        await Scan();
        _library.ArchiveGoneFiles();
    }

    private int Show(string name, int tmdbId, int episodes)
    {
        var id = _titles.Upsert(new TitleDetails(tmdbId, TitleKind.Show, name, 2015, null, null, 8.5, $"/{tmdbId}.jpg", 45, [1]));
        _titles.UpsertEpisodes(id, new SeasonDetails(
            1, [.. Enumerable.Range(1, episodes).Select(n => new EpisodeDetails(1, n, $"Episode {n}", 45, new DateOnly(2015, 1, n)))]));
        return id;
    }

    private int Movie(string name, int tmdbId) =>
        _titles.Upsert(new TitleDetails(tmdbId, TitleKind.Movie, name, 2020, null, null, 7.0, $"/{tmdbId}.jpg", 100, []));

    /// <summary>A file on disk with its row, on the title.</summary>
    private async Task<int> FileOf(int titleId, string relPath, params int[] episodes)
    {
        _lib.File(relPath, 4096 + relPath.Length);
        await Scan();
        var id = IdOf(relPath);
        _matches.SetMatch(id, titleId, _titles.EpisodeIds(titleId, episodes.Select(n => (1, n))), 1.0, "auto");
        return id;
    }

    /// <summary>A watched movie with one file, and another one beside it that stays.</summary>
    private async Task<(int Title, int File)> WatchedMovie()
    {
        await FileOf(Movie("Heat", 949), @"Heat (1995)\Heat.mkv");
        var dune = Movie("Dune", 438631);
        var file = await FileOf(dune, @"Dune (2021)\Dune.mkv");
        _library.SetWatched(file, true);
        return (dune, file);
    }

    private int IdOf(string relPath) => _files.ByFolder(_folder.Id).Single(f => f.RelPath == relPath).Id;

    private T Scalar<T>(string sql, object? args = null)
    {
        using var connection = _db.Open();
        return connection.ExecuteScalar<T>(sql, args)!;
    }

    private bool Stored(int titleId) => _titles.Get(titleId) is not null;

    private bool IsArchived(int titleId) => _library.Archived(includeHidden: true).Any(t => t.Card.TitleId == titleId);

    private bool InLibrary(int titleId) =>
        _library.Titles(TitleKind.Movie, TitleSort.Name, includeHidden: true)
            .Concat(_library.Titles(TitleKind.Show, TitleSort.Name, includeHidden: true)).Any(t => t.TitleId == titleId);

    [Fact]
    public void ADrive_IsKnownByItsVolume()
    {
        Assert.NotNull(DriveIdentity.Of(_lib.Root));
        Assert.Equal(DriveIdentity.Of(_lib.Root), DriveIdentity.Of(_dir));
        Assert.Null(DriveIdentity.Of(@"\\?\Volume{00000000-0000-0000-0000-000000000000}\Movies"));
    }

    // ---- Files deleted outside the app ----

    [Fact]
    public async Task DeletedFile_TakesItsTitleToTheArchive_WithItsHistory()
    {
        var (dune, file) = await WatchedMovie();
        _lib.Delete(@"Dune (2021)\Dune.mkv");

        await Pass();

        Assert.Equal((true, false), (IsArchived(dune), InLibrary(dune)));
        Assert.Null(_files.Get(file));
        var archived = Assert.Single(_library.Archived(includeHidden: false));
        Assert.True(archived.Card.Watched);
        Assert.Equal((true, false), (archived.Card.NoFile, archived.Card.Archive!.CanReturn));
        var move = Assert.Single(_moves);
        Assert.Equal(ArchiveReason.FilesDeleted, move.Reason);
        Assert.Equal([new MovedTitle(dune, "Dune", false)], move.Titles);
    }

    [Fact]
    public async Task DeletedSeason_LeavesTheShowInTheLibrary_WithItsEpisodesWatched()
    {
        var show = Show("Lost", 4607, 2);
        var first = await FileOf(show, @"Lost\Lost.S01E01.mkv", 1);
        await FileOf(show, @"Lost\Lost.S01E02.mkv", 2);
        _library.SetWatched(first, true);
        await Pass();
        _lib.Delete(@"Lost\Lost.S01E01.mkv");

        await Pass();

        Assert.Equal((false, true), (IsArchived(show), InLibrary(show)));
        var episodes = _library.Title(show)!.Seasons.Single().Episodes;
        Assert.Equal([(true, null), (false, (int?)IdOf(@"Lost\Lost.S01E02.mkv"))], episodes.Select(e => (e.Watched, e.FileId)));
        Assert.Empty(_moves);
    }

    [Fact]
    public async Task SettingOff_LeavesDeletedFilesMarkedMissing()
    {
        var (dune, file) = await WatchedMovie();
        _archives = false;
        _lib.Delete(@"Dune (2021)\Dune.mkv");

        await Pass();

        Assert.True(_files.Get(file)!.Missing);
        Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
        Assert.True(_library.Titles(TitleKind.Movie, TitleSort.Name, false).Single(t => t.TitleId == dune).Missing);
    }

    [Fact]
    public async Task HiddenTitle_StaysHiddenInTheArchive_AlsoWhenOnlyItsFileWasHidden()
    {
        var (dune, file) = await WatchedMovie();
        _library.SetHidden(TargetKind.File, file, true);
        _lib.Delete(@"Dune (2021)\Dune.mkv");

        await Pass();

        Assert.Empty(_library.Archived(includeHidden: false));
        Assert.True(IsArchived(dune));
        Assert.True(Assert.Single(_moves).Titles.Single().Hidden);
    }

    // ---- What must never archive a title ----

    [Fact]
    public async Task UnpluggedDrive_ArchivesNothing()
    {
        var (dune, file) = await WatchedMovie();
        await Pass();
        Directory.Move(_lib.Root, _lib.Root + "-unplugged");
        try
        {
            await Pass();

            Assert.NotNull(_files.Get(file));
            Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
        }
        finally
        {
            Directory.Move(_lib.Root + "-unplugged", _lib.Root);
        }

        await Pass();
        Assert.False(_files.Get(file)!.Missing);
        Assert.Empty(_moves);
    }

    [Fact]
    public async Task DriveUnpluggedAfterTheScan_ArchivesNothing()
    {
        var (dune, file) = await WatchedMovie();
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        await Scan();
        Directory.Move(_lib.Root, _lib.Root + "-unplugged");
        try
        {
            _library.ArchiveGoneFiles();

            Assert.True(_files.Get(file)!.Missing);
            Assert.False(IsArchived(dune));
        }
        finally
        {
            Directory.Move(_lib.Root + "-unplugged", _lib.Root);
        }
    }

    [Fact]
    public async Task AnotherDriveWithTheSameLetter_ArchivesNothing()
    {
        var (dune, file) = await WatchedMovie();
        await Pass();
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        _lib.Delete(@"Heat (1995)\Heat.mkv");
        _lib.File("Holiday.mkv", 900);
        _drive = "0000BBBB";

        await Pass();
        await Pass(); // its own files are known by now, and still newer than the ones that are gone

        Assert.True(_files.Get(file)!.Missing);
        Assert.False(IsArchived(dune));
        Assert.Empty(_moves);
    }

    [Fact]
    public async Task LastFilesOfAFolder_AreArchived_OnTheDriveTheyWereFoundOn()
    {
        var (dune, _) = await WatchedMovie();
        await Pass();
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        _lib.Delete(@"Heat (1995)\Heat.mkv");

        await Pass();

        Assert.True(IsArchived(dune));
        Assert.Equal(2, Assert.Single(_moves).Titles.Count);
    }

    [Fact]
    public async Task SharedFolderThatIsSuddenlyEmpty_ArchivesNothing()
    {
        _driveType = DriveType.Network;
        var (dune, file) = await WatchedMovie();
        await Pass();
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        _lib.Delete(@"Heat (1995)\Heat.mkv");

        await Pass();

        Assert.True(_files.Get(file)!.Missing);
        Assert.False(IsArchived(dune));
    }

    [Fact]
    public async Task FileDeletedFromASharedFolder_IsArchived_WhileAnotherIsThere()
    {
        _driveType = DriveType.Network;
        var (dune, _) = await WatchedMovie();
        _lib.Delete(@"Dune (2021)\Dune.mkv");

        await Pass();

        Assert.True(IsArchived(dune));
    }

    [Fact]
    public async Task FolderSwitchedOff_OrNotScannedYet_IsLeftAlone()
    {
        var (dune, _) = await WatchedMovie();
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        await Scan();
        _folders.SetEnabled(_folder.Id, false);
        _library.ArchiveGoneFiles();
        Assert.False(IsArchived(dune));

        _folders.SetEnabled(_folder.Id, true);
        var restarted = new LocalLibrary(_db, new FakeMetadataProvider(), timeProvider: _clock) { DriveOf = _ => _drive };
        restarted.ArchiveGoneFiles();
        Assert.False(IsArchived(dune));
    }

    [Fact]
    public async Task TitleWithAnotherFileOnAnUnpluggedDrive_StaysInTheLibrary()
    {
        var dune = Movie("Dune", 438631);
        await FileOf(dune, @"Dune (2021)\Dune.mkv");
        await FileOf(Movie("Heat", 949), "Heat.mkv");
        _other.File("Dune.2160p.mkv", 5000);
        await Scan();
        var copy = _files.ByFolder(_second.Id).Single().Id;
        _matches.SetMatch(copy, dune, [], 1.0, "auto");
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        Directory.Move(_other.Root, _other.Root + "-unplugged");
        try
        {
            await Pass();

            Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
            Assert.NotNull(_files.Get(copy));
        }
        finally
        {
            Directory.Move(_other.Root + "-unplugged", _other.Root);
        }
    }

    [Fact]
    public async Task FileMovedToAnotherLibraryFolder_KeepsItsRow()
    {
        var (dune, file) = await WatchedMovie();
        File.Move(_lib.PathOf(@"Dune (2021)\Dune.mkv"), _other.PathOf("Dune.mkv"));

        await Pass();

        Assert.False(_files.Get(file)!.Missing);
        Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
        Assert.Empty(_moves);
    }

    [Fact]
    public async Task GoneFileWithANewCopyThatIsNotIdentifiedYet_WaitsForIt()
    {
        var (dune, file) = await WatchedMovie();
        var parsed = _files.Get(file)!.Parsed;
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        _lib.File(@"Dune (2021)\Dune.2160p.mkv", 9000);

        await Pass();

        Assert.Equal(parsed.Title, _files.Get(IdOf(@"Dune (2021)\Dune.2160p.mkv"))!.Parsed.Title);
        Assert.NotNull(_files.Get(file));
        Assert.False(IsArchived(dune));

        _matches.SetMatch(IdOf(@"Dune (2021)\Dune.2160p.mkv"), dune, [], 1.0, "auto");
        Assert.Null(_files.Get(file)); // the copy took its place
        await Pass();
        Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
    }

    [Fact]
    public async Task CopyMatchedBeforeTheOldFileWasDeleted_TakesOverWhereItWasLeft()
    {
        var (dune, file) = await WatchedMovie();
        new ProgressStore(_db, _clock).Save(1, file, 1200, 6000);
        var copy = await FileOf(dune, @"New drive\Dune.mkv");
        _lib.Delete(@"Dune (2021)\Dune.mkv");

        await Pass();

        Assert.Null(_files.Get(file));
        Assert.Equal(1200, new ProgressStore(_db, _clock).Get(1, copy)!.PositionS);
        Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
    }

    [Fact]
    public async Task OneOfTwoCopies_LeavesWithNoWordOnTheHistory()
    {
        var (dune, _) = await WatchedMovie();
        await FileOf(dune, @"Dune (2021)\Dune 4K.mkv");
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        await Scan();
        _archives = false;

        Assert.Equal(new AfterFiles(0, 0), _library.AfterRemovingMissing(TargetKind.Title, [dune]));
        Assert.Equal(1, _library.RemoveMissing(TargetKind.Title, dune));

        Assert.True(InLibrary(dune));
    }

    // ---- Deleted in the app ----

    [Fact]
    public async Task DeleteFromDisk_ArchivesTheTitle()
    {
        var (dune, _) = await WatchedMovie();
        var preview = _library.PreviewDelete(dune);
        Assert.Equal(new AfterFiles(Archived: 1, Forgotten: 0), preview.After);

        var result = await _library.DeleteFromDiskAsync(preview);

        Assert.Single(result.Deleted);
        Assert.True(IsArchived(dune));
        Assert.Equal(ArchiveReason.FilesDeleted, Assert.Single(_moves).Reason);
    }

    [Fact]
    public async Task DeleteFromDisk_WithTheSettingOff_ForgetsTheTitle_AndThePictureChosenForIt()
    {
        var (dune, _) = await WatchedMovie();
        _library.SetPosterImage(dune, [1, 2, 3]);
        var poster = _library.Poster(dune)!.Path!;
        Assert.NotNull(_posters.PathOf(poster));
        _archives = false;
        var preview = _library.PreviewDelete(dune);
        Assert.Equal(new AfterFiles(Archived: 0, Forgotten: 1), preview.After);

        await _library.DeleteFromDiskAsync(preview);

        Assert.False(Stored(dune));
        Assert.Null(_posters.PathOf(poster));
        Assert.Empty(_moves);
    }

    [Fact]
    public async Task DeleteFromDisk_WithTheSettingOff_KeepsARememberedPick_WithoutTheHistory()
    {
        _archives = false;
        var lost = Show("Lost", 4607, 2);
        var file = await FileOf(lost, @"Lost\Lost.S01E01.mkv", 1);
        _matches.AddRule(_folder.Id, "Lost", "Lost", lost);
        _library.SetWatched(file, true);
        _library.SetShowWatched(lost, true);

        await _library.DeleteFromDiskAsync(_library.PreviewDelete(lost));

        Assert.False(InLibrary(lost));
        Assert.Equal(lost, _matches.FindRule(_folder.Id, "Lost", "Lost"));
        Assert.Equal((0, 0), (Scalar<int>("SELECT COUNT(*) FROM title_watched"), Scalar<int>("SELECT COUNT(*) FROM episode_watched")));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DeleteFromDisk_WithTheSettingOff_KeepsATitleThatIsSavedOrInACollection(bool saved)
    {
        var (dune, _) = await WatchedMovie();
        if (saved) _watchlist.Add(new TitleDetails(438631, TitleKind.Movie, "Dune", 2021, null, null, 7.8, "/dune.jpg", 155, []));
        else _collections.Create("Sand", [dune]);
        _archives = false;
        var preview = _library.PreviewDelete(dune);
        Assert.Equal(new AfterFiles(0, 0), preview.After);

        await _library.DeleteFromDiskAsync(preview);

        Assert.True(Stored(dune));
        Assert.Equal((false, false), (IsArchived(dune), InLibrary(dune)));
        if (saved) return;

        // Only the collection has it now, and shows it.
        var card = Assert.Single(Assert.Single(_library.Collections(includeHidden: false)).Titles);
        Assert.Equal((dune, false, null), (card.TitleId, card.State!.OnDisk, card.Archive));
        Assert.Equal("Dune", _library.Title(dune)!.Name);
    }

    [Fact]
    public async Task ATitleOnlyInACollection_StillShowsThere_WhenAnotherAccountSavesIt()
    {
        var (dune, _) = await WatchedMovie();
        _collections.Create("Sand", [dune]);
        _archives = false;
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(dune));
        Scalar<int>("INSERT INTO users(id, name, role, created_at) VALUES (2, 'Sam', 'viewer', '2026-01-01') RETURNING id");

        new WatchlistStore(_db, _clock, userId: 2).Add(new TitleDetails(438631, TitleKind.Movie, "Dune", 2021, null, null, 7.8, "/dune.jpg", 155, []));
        _library.NotifyProgressChanged();

        Assert.Equal(dune, Assert.Single(Assert.Single(_library.Collections(includeHidden: false)).Titles).TitleId);
        Assert.Equal("Dune", _library.Title(dune)!.Name);
    }

    [Fact]
    public async Task RemoveFromLibrary_ForgetsWithTheSettingOff_AndArchivesWithItOn()
    {
        var (dune, _) = await WatchedMovie();
        var heat = _titles.ByTmdb(949, TitleKind.Movie)!.Id;
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        _lib.Delete(@"Heat (1995)\Heat.mkv");
        await Scan();

        _archives = false;
        Assert.Equal(new AfterFiles(0, Forgotten: 2), _library.AfterRemovingMissing(TargetKind.Title, [dune, heat]));
        Assert.Equal(1, _library.RemoveMissing(TargetKind.Title, dune));
        Assert.False(Stored(dune));

        _archives = true;
        Assert.Equal(new AfterFiles(Archived: 1, 0), _library.AfterRemovingMissing(TargetKind.Title, [heat]));
        Assert.Equal(1, _library.RemoveMissing(TargetKind.Title, heat));
        Assert.True(IsArchived(heat));
    }

    [Fact]
    public async Task RemovedFolder_ArchivesItsTitles_OrForgetsThemWithTheSettingOff()
    {
        var (dune, _) = await WatchedMovie();
        _other.File("Alien.mkv", 5000);
        await Scan();
        var alien = Movie("Alien", 348);
        _matches.SetMatch(_files.ByFolder(_second.Id).Single().Id, alien, [], 1.0, "auto");

        _library.RemoveFolder(_folder.Id);

        Assert.True(IsArchived(dune));
        Assert.Equal((ArchiveReason.FolderRemoved, 2), (Assert.Single(_moves).Reason, _moves[0].Titles.Count));
        Assert.Equal([_second.Id], _folders.All().Select(f => f.Id));

        _archives = false;
        _library.RemoveFolder(_second.Id);
        Assert.False(Stored(alien));
        Assert.True(IsArchived(dune));
        Assert.Single(_moves);
    }

    // ---- By hand ----

    [Fact]
    public async Task MovedToTheArchiveByHand_LeavesEveryListForEveryone_AndStillPlays()
    {
        var (dune, file) = await WatchedMovie();
        _library.SetWatched(file, false);
        new ProgressStore(_db, _clock).Save(1, file, 600, 6000);
        Assert.Single(_library.ContinueWatching(10));

        _library.MoveToArchive([dune]);

        Assert.False(InLibrary(dune));
        Assert.Empty(_library.ContinueWatching(10));
        Assert.DoesNotContain(_library.RecentlyAdded(10), c => c.TitleId == dune);
        Assert.Empty(_library.SearchLocal("Dune", 10));
        Assert.DoesNotContain(_library.ForViewer(new Viewer(1, null, OverNetwork: true)).Titles(TitleKind.Movie, TitleSort.Name, false), c => c.TitleId == dune);
        Assert.Equal(file, _library.NextEpisodeFileId(dune));
        Assert.NotNull(_library.Title(dune)!.Archive);
        var card = Assert.Single(_library.Archived(false)).Card;
        Assert.False(card.NoFile);
        Assert.Equal((true, true), (card.State!.OnDisk, card.Archive!.CanReturn));
        Assert.Empty(_moves);

        await Pass(); // the next scan finds the same files and changes nothing
        Assert.True(IsArchived(dune));

        _library.BackToLibrary([dune]);
        Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
    }

    [Fact]
    public async Task FileOfAnArchivedTitle_IdentifiedAgain_LeavesItArchived()
    {
        var (dune, file) = await WatchedMovie();
        _library.MoveToArchive([dune]);

        _matches.SetMatch(file, dune, [], 1.0, "auto");

        Assert.True(IsArchived(dune));
    }

    [Fact]
    public async Task ArchivedPlaceholder_TakesTheTitleItsFileTurnsOutToBe_AlongToTheArchive()
    {
        _lib.File("Mystery.mkv", 5000);
        await Scan();
        var file = IdOf("Mystery.mkv");
        var placeholder = _titles.UpsertProvisional("Mystery", TitleKind.Movie, null);
        _matches.SetProvisional(file, placeholder);
        _library.MoveToArchive([placeholder]);

        var movie = Movie("Mystery Men", 9824);
        _matches.SetMatch(file, movie, [], 1.0, "auto");
        _titles.DeleteUnkeptProvisional();

        Assert.True(IsArchived(movie));
        Assert.False(Stored(placeholder));
    }

    [Fact]
    public async Task ArchivedWrongMatch_LeavesTheArchive_UnlessSomethingElseKeepsIt()
    {
        var (wrong, saved) = (Movie("Attack", 1), Movie("Attack on Titan", 2));
        var file = await FileOf(wrong, @"Heat (1995)\Heat.mkv");
        var second = await FileOf(saved, @"Heat (1995)\Heat 2.mkv");
        _watchlist.Add(new TitleDetails(2, TitleKind.Movie, "Attack on Titan", 2015, null, null, 5.0, "/2.jpg", 98, []));
        _library.MoveToArchive([wrong, saved]);

        var heat = Movie("Heat", 949);
        _matches.SetMatch(file, heat, [], 1.0, "auto");
        _matches.SetMatch(second, heat, [], 1.0, "auto");

        Assert.Equal((false, true), (IsArchived(wrong), IsArchived(saved)));
    }

    [Fact]
    public async Task NewFileOfAnArchivedTitle_BringsItBack_WithItsHistory()
    {
        var (dune, _) = await WatchedMovie();
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(dune));
        var returned = new List<int>();
        _matches.TitleReturned += returned.Add;

        await FileOf(dune, @"Dune (2021)\Dune.2160p.mkv");

        Assert.Equal((false, true), (IsArchived(dune), InLibrary(dune)));
        Assert.True(_library.Titles(TitleKind.Movie, TitleSort.Name, false).Single(t => t.TitleId == dune).Watched);
        Assert.Equal([dune], returned);

        _moves.Clear();
        _library.ReportReturned(returned);
        Assert.Equal((ArchiveReason.FileFound, "Dune"), (_moves.Single().Reason, _moves.Single().Titles.Single().Name));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task NewFileThatNeedsReview_BringsItsTitleBack_OnceReviewed(bool matched)
    {
        var show = Show("Lost", 4607, 2);
        await FileOf(show, @"Lost\Lost.S01E01.mkv", 1);
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(show));
        var returned = new List<int>();
        _matches.TitleReturned += returned.Add;
        _lib.File(@"Lost\Lost pilot.mkv", 5000);
        await Scan();
        var file = IdOf(@"Lost\Lost pilot.mkv");

        _matches.SetReview(file, [], show);

        Assert.True(IsArchived(show));
        Assert.Empty(returned);

        if (matched) _matches.SetUserMatch(file, show, _titles.EpisodeIds(show, [(1, 1)]), rule: null);
        else _library.LeaveUnmatched(file);

        Assert.Equal((false, true), (IsArchived(show), InLibrary(show)));
    }

    // A new file with the same name isn't what was archived.
    [Fact]
    public async Task NewFileNamedLikeAnArchivedPlaceholder_GoesToTheLibrary_OnceReviewed()
    {
        var placeholder = _titles.UpsertProvisional("Mystery", TitleKind.Movie, null);
        await FileOf(placeholder, @"Mystery\Mystery.mkv");
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(placeholder));
        _lib.File(@"Mystery\Mystery.1080p.mkv", 6000);
        await Scan();
        var file = IdOf(@"Mystery\Mystery.1080p.mkv");
        _matches.SetReview(file, [], placeholder);
        Assert.True(IsArchived(placeholder));

        var movie = Movie("Mystery Men", 9824);
        _matches.SetUserMatch(file, movie, [], rule: null);

        Assert.Equal((false, true), (IsArchived(movie), InLibrary(movie)));
    }

    [Fact]
    public async Task ArchivedShowWithFiles_StaysArchived_WhenAnOlderFileOfItIsReviewed()
    {
        var show = Show("Lost", 4607, 2);
        await FileOf(show, @"Lost\Lost.S01E01.mkv", 1);
        var waiting = await FileOf(show, @"Lost\Lost pilot.mkv");
        _matches.SetReview(waiting, [], show);
        _library.MoveToArchive([show]);

        _matches.SetUserMatch(waiting, show, _titles.EpisodeIds(show, [(1, 2)]), rule: null);

        Assert.True(IsArchived(show));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LastFilesOfATitleDeleted_WhileAnotherNeedsReview_LeaveAsTheLastOnesDo(bool archives)
    {
        _archives = archives;
        var show = Show("Lost", 4607, 2);
        _library.SetWatched(await FileOf(show, @"Lost\Lost.S01E01.mkv", 1), true);
        _matches.SetReview(await FileOf(show, @"Lost\Lost pilot.mkv"), [], show);

        var preview = _library.PreviewDelete(show);
        await _library.DeleteFromDiskAsync(preview);

        Assert.Equal(archives ? new AfterFiles(1, 0) : new AfterFiles(0, 1), preview.After);
        Assert.Equal((archives, false), (IsArchived(show), InLibrary(show)));
        Assert.Equal(archives ? 1 : 0, Scalar<int>("SELECT COUNT(*) FROM episode_watched"));
        Assert.Equal(1, _library.NeedsReviewCount());
    }

    [Fact]
    public async Task FilesThatNeedReview_LeaveNothingInTheArchive_WhenTheyAreDeleted()
    {
        await FileOf(Movie("Heat", 949), @"Heat (1995)\Heat.mkv");
        var birthday = _titles.UpsertProvisional("Birthday", TitleKind.Movie, null);
        _matches.SetReview(await FileOf(birthday, @"Home\Birthday.mkv"), [], birthday);
        _lib.Delete(@"Home\Birthday.mkv");

        await Pass();

        Assert.False(Stored(birthday));
        Assert.Empty(_library.Archived(includeHidden: true));
        Assert.Empty(_moves);
    }

    [Fact]
    public async Task BackToLibrary_IgnoresATitleWithNoFile()
    {
        var (dune, _) = await WatchedMovie();
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(dune));

        _library.BackToLibrary([dune]);

        Assert.True(IsArchived(dune));
    }

    [Fact]
    public async Task RemoveFromArchive_ForgetsATitleWithNoFile_AndRefusesOneThatHasOne()
    {
        var (dune, _) = await WatchedMovie();
        var heat = _titles.ByTmdb(949, TitleKind.Movie)!.Id;
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(dune));
        _library.MoveToArchive([heat]);

        Assert.Equal(1, _library.RemoveFromArchive([dune, heat]));

        Assert.False(Stored(dune));
        Assert.True(IsArchived(heat));
        Assert.Equal(0, Scalar<int>("SELECT COUNT(*) FROM title_watched"));
    }

    [Fact]
    public async Task RemoveFromArchive_SaysBeforehandWhichHistoryGoes()
    {
        var (gone, file) = await WatchedMovie();
        var kept = Movie("Alien", 348);
        await FileOf(kept, @"Alien (1979)\Alien.mkv");
        var held = Movie("Ronin", 8195);
        await FileOf(held, @"Ronin (1998)\Ronin.mkv");
        _collections.Create("Space", [kept]);
        _lib.Delete(@"Dune (2021)\Dune.mkv");
        _lib.Delete(@"Alien (1979)\Alien.mkv");
        await Pass();
        _library.MoveToArchive([held]);

        // One goes for good, one stays in its collection, and one has its file.
        Assert.Equal(new AfterFiles(0, Forgotten: 1), _library.AfterRemovingFromArchive([gone, kept, held]));
        Assert.Equal(new AfterFiles(0, Forgotten: 0), _library.AfterRemovingFromArchive([kept]));
        Assert.True(IsArchived(gone));
    }

    [Fact]
    public async Task Search_FindsArchivedTitles_ApartFromTheLibrarys()
    {
        await WatchedMovie();
        var (archived, hidden) = (Movie("Heat Wave", 2), Movie("Heatstroke", 3));
        await FileOf(archived, @"Heat Wave (2020)\Heat Wave.mkv");
        await FileOf(hidden, @"Heatstroke (2020)\Heatstroke.mkv");
        Assert.Empty(_library.SearchArchive("heat", 10));

        _library.MoveToArchive([archived, hidden]);
        _library.SetTitlesHidden([hidden], true);

        Assert.Equal(["Heat"], _library.SearchLocal("heat", 10).Select(t => t.Name));
        Assert.Equal(["Heat Wave"], _library.SearchArchive("heat", 10).Select(t => t.Name));
        Assert.Equal(["Heat Wave"], _library.SearchArchive("haet wave", 10).Select(t => t.Name)); // mistyped
        Assert.Equal((archived, null, null),
            (_library.ArchivedId(2, TitleKind.Movie), _library.ArchivedId(2, TitleKind.Show), _library.ArchivedId(949, TitleKind.Movie)));
        Assert.Empty(_library.ForViewer(new Viewer(1, null, OverNetwork: true)).SearchLocal("heat wave", 10));
    }

    [Fact]
    public async Task RemoveFromArchive_LeavesATitleInItsCollection()
    {
        var (dune, _) = await WatchedMovie();
        _collections.Create("Sand", [dune]);
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(dune));
        Assert.NotNull(Assert.Single(_library.Collections(false).Single().Titles).Archive);

        Assert.Equal(1, _library.RemoveFromArchive([dune]));

        Assert.False(IsArchived(dune));
        Assert.Equal(dune, _library.Collections(false).Single().Titles.Single().TitleId);
    }

    [Fact]
    public async Task MovieWithNoFile_CanBeMarkedWatchedAndUnwatched()
    {
        var (dune, _) = await WatchedMovie();
        await _library.DeleteFromDiskAsync(_library.PreviewDelete(dune));

        _library.SetTitleWatched(dune, [], false);
        Assert.False(_library.Title(dune)!.Watched);
        _library.MarkWatched([dune], [], true);
        Assert.True(Assert.Single(_library.Archived(false)).Card.State!.AllWatched);
        _library.MarkWatched([dune], [], false);
        Assert.False(_library.Title(dune)!.Watched);
        _library.SetTitleWatched(dune, [], true);

        // A new file is watched with it, and unwatching that takes the mark back.
        var file = await FileOf(dune, @"Dune (2021)\Dune.2160p.mkv");
        Assert.True(_library.Title(dune)!.Watched);
        _library.SetTitleWatched(dune, [file], false);
        Assert.False(_library.Title(dune)!.Watched);
    }

    [Fact]
    public async Task ArchivedShow_CountsTheEpisodesWatched()
    {
        var show = Show("Lost", 4607, 3);
        var file = await FileOf(show, @"Lost\Lost.S01E01.mkv", 1);
        _library.SetWatched(file, true);

        await _library.DeleteFromDiskAsync(_library.PreviewDelete(show));

        var archived = Assert.Single(_library.Archived(false));
        Assert.Equal((1, 3, false, true),
            (archived.WatchedEpisodes, archived.AiredEpisodes, archived.Card.Watched, archived.Card.State!.AnyWatched));
        var title = _library.Title(show)!;
        Assert.Equal((false, false), (title.Missing, title.Archive!.CanReturn));
        Assert.Equal([true, false, false], title.Seasons.Single().Episodes.Select(e => e.Watched));
    }
}
