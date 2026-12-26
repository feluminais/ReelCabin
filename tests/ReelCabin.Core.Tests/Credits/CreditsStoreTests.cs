using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Credits;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Tests.Credits;

public sealed class CreditsStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly LibraryDatabase _db;
    private readonly CreditsStore _store;

    public CreditsStoreTests()
    {
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _store = new CreditsStore(_db);
        using var connection = _db.Open();
        connection.Execute(
            """
            INSERT INTO folders(id, path, enabled, added_at) VALUES (1, 'D:\Video', 1, '2026-01-01'), (2, 'E:\Off', 0, '2026-01-01');
            INSERT INTO titles(id, tmdb_id, kind, name) VALUES (1, 10, 'movie', 'Heat'), (2, 20, 'show', 'Lost');
            INSERT INTO files(id, folder_id, rel_path, size, mtime, duration_s, first_seen, missing, parsed_json) VALUES
                (1, 1, 'Heat.mkv', 100, 1, 7000, '2026-01-05', 0, '{}'),
                (2, 1, 'Lost\S1\2.mkv', 100, 1, 1300, '2026-01-02', 0, '{}'),
                (3, 1, 'Lost\S1\1.mkv', 100, 1, 1300, '2026-01-02', 0, '{}'),
                (4, 1, 'Lost\S2\1.mkv', 100, 1, 1300, '2026-01-03', 0, '{}'),
                (5, 1, 'gone.mkv', 100, 1, 1300, '2026-01-09', 1, '{}'),
                (6, 2, 'off.mkv', 100, 1, 1300, '2026-01-09', 0, '{}'),
                (7, 1, 'unknown.mkv', 100, 1, 1300, '2026-01-09', 0, '{}');
            INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES
                (1, 1, 1, 'auto'), (2, 2, 1, 'auto'), (3, 2, 1, 'auto'), (4, 2, 1, 'auto'), (5, 2, 1, 'auto'), (6, 2, 1, 'auto');
            """);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void StartOf_FileNeverRead_IsUnknown()
    {
        Assert.Null(_store.StartOf(1));
        Assert.Null(_store.StartOf(999));
    }

    [Theory]
    [InlineData(CreditsConfidence.High, 6500.0)]
    [InlineData(CreditsConfidence.Low, null)]
    public void StartOf_GivesOnlyASureAnswer(CreditsConfidence confidence, double? expected)
    {
        Found(1, 6500, confidence);

        Assert.Equal(expected, _store.StartOf(1));
    }

    [Fact]
    public void WhatAPlayerOpens_NamesTheTitleAndTheCreditsStart()
    {
        _store.SetOwn(1, 6500);
        var source = new LocalPlaybackSource(new FileStore(_db), new ProgressStore(_db), credits: _store);

        var film = source.FindByLocator(@"D:\Video\Heat.mkv");
        var unmatched = source.FindByLocator(@"D:\Video\unknown.mkv");

        Assert.Equal((1, 6500), (film?.TitleId, film?.CreditsStartS));
        Assert.Equal((null, null), (unmatched?.TitleId, unmatched?.CreditsStartS));
    }

    [Fact]
    public void StartOf_FileReplacedSinceItWasRead_IsUnknown_AndItIsReadAgain()
    {
        Found(1, 6500);
        Assert.DoesNotContain(_store.Files(), f => f is { FileId: 1, Due: true });

        Sql("UPDATE files SET size = 101 WHERE id = 1");

        Assert.Null(_store.StartOf(1));
        Assert.Contains(_store.Files(), f => f is { FileId: 1, Due: true });
        Assert.Empty(_store.Measurements([1]));
    }

    [Fact]
    public void SetOwn_Wins_AndNothingReadLaterChangesIt()
    {
        Assert.False(_store.HasOwn(1));
        Assert.True(_store.SetOwn(1, 6400));
        Assert.True(_store.HasOwn(1));
        Found(1, 6500);

        Assert.Equal(6400, _store.StartOf(1));

        Sql("UPDATE files SET size = 101, mtime = 2 WHERE id = 1");
        Assert.Equal(6400, _store.StartOf(1));
        Found(1, 6600);
        Assert.Equal(6400, _store.StartOf(1));

        Assert.True(_store.SetOwn(1, null));
        Assert.False(_store.HasOwn(1));
        Assert.Equal(6600, _store.StartOf(1));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, -5)]
    [InlineData(1, 7000)] // the film's length
    [InlineData(1, double.NaN)]
    [InlineData(1, double.PositiveInfinity)]
    [InlineData(999, 60)]
    public void SetOwn_TimeOutsideTheVideo_OrNoSuchFile_IsRefused(int fileId, double startS)
    {
        Assert.False(_store.SetOwn(fileId, startS));
        Assert.Null(_store.StartOf(fileId));
    }

    [Fact]
    public void Files_LeavesOutWhatCantBeRead_AndPutsTheLastUsedSeasonFirst()
    {
        Assert.Equal([1, 4, 3, 2], _store.Files().Select(f => f.FileId));

        Sql("INSERT INTO progress(user_id, file_id, last_played) VALUES (1, 2, '2026-02-01')");

        var files = _store.Files();
        Assert.Equal([3, 2, 1, 4], files.Select(f => f.FileId));
        Assert.All(files, f => Assert.True(f.Due));
        Assert.Equal(files[0].Season, files[1].Season);
        Assert.Null(files[2].Season);
        Assert.NotEqual(files[0].Season, files[3].Season);
        Assert.Equal(@"D:\Video\Lost\S1\1.mkv", files[0].FullPath);
    }

    [Fact]
    public void SaveMeasurement_IsReadBackAsItWas_AndTellsNoPage()
    {
        var signs = new CreditsMeasurement(1300, null, null, 1260.5, [0, 1255], new EndPattern([30.5, 20, 10], [5, 6, 7], [true, false, true]));
        var before = _db.Writes;

        _store.SaveMeasurement(File(2), signs);
        _store.SaveMeasurement(File(3), null);

        Assert.Equal(before, _db.Writes);
        var read = Assert.Single(_store.Measurements([2, 3, 4]));
        Assert.Equal(2, read.Key);
        Assert.Equivalent(signs, read.Value, strict: true);
        Assert.Equal([1, 4], _store.Files().Where(f => f.Due).Select(f => f.FileId)); // one with no index isn't opened again
    }

    [Theory]
    [InlineData(100, 6400.0)]
    [InlineData(101, null)] // another release, whose credits can start elsewhere
    public void OwnTime_FollowsAMovedFile_ButNotToAnotherRelease(long newSize, double? expected)
    {
        _store.SetOwn(1, 6400);
        Sql($"""
            UPDATE folders SET path = '{_dir}' WHERE id = 1; -- one that is there, so the file is known to be gone
            UPDATE files SET missing = 1 WHERE id = 1;
            INSERT INTO files(id, folder_id, rel_path, size, mtime, duration_s, first_seen, missing, parsed_json)
                VALUES (8, 1, 'Moved\Heat.mkv', {newSize}, 2, 7000, '2026-01-10', 0, '{"{}"}');
            """);

        new MatchStore(_db).SetMatch(8, 1, [], 1, "auto", out var replaced);

        Assert.Equal(1, replaced);
        Assert.Equal(expected, _store.StartOf(8));
    }

    private void Found(int fileId, double startS, CreditsConfidence confidence = CreditsConfidence.High)
    {
        _store.SaveMeasurement(File(fileId), new CreditsMeasurement(7000, null, null, null, [], null));
        _store.SaveAnswers([(fileId, new CreditsAnswer(startS, CreditsMethod.LastChapter, confidence))]);
    }

    private CreditsFile File(int id) => _store.Files().Single(f => f.FileId == id);

    private void Sql(string sql)
    {
        using var connection = _db.Open();
        connection.Execute(sql);
    }
}
