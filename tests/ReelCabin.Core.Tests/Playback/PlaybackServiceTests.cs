using Dapper;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.MpcHc;
using ReelCabin.Core.Tests.Players;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Remote;
using ReelCabin.Core.Scanning;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Core.Tests.Support;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Tests.Playback;

public sealed class PlaybackServiceTests : IDisposable
{
    private const double Hour = 6000; // a 100-minute film, in seconds
    private const int Owner = LibraryDatabase.OwnerId;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly TempLibrary _library = new();
    private readonly LibraryDatabase _db;
    private readonly FileStore _files;
    private readonly ProgressStore _progress;
    private readonly LocalPlaybackSource _source;
    private readonly ActivityHub _hub = new();
    private readonly SteppedClock _clock = new();
    private readonly SettingsStore _settings;
    private readonly PlaybackService _service;
    private readonly int _folderId;
    private bool _playerInstalled = true;

    public PlaybackServiceTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new LibraryDatabase(Path.Combine(_dir, "library.db"));
        _files = new FileStore(_db);
        _progress = new ProgressStore(_db);
        _source = new LocalPlaybackSource(_files, _progress);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
        _settings.Save(new AppSettings { DefaultPlayerId = "mpv" });
        _folderId = new FolderStore(_db).Add(_library.Root).Id;

        var detector = new PlayerDetector(_ => _playerInstalled, () => [], _hub);
        _service = new PlaybackService(_source, _source, detector, _settings, _hub,
            (player, tracks) =>
            {
                var session = new FakePlayerSession(player.TracksProgress);
                Sessions.Add(session);
                StartedIn.Add(player.Id);
                StartedWith.Add(tracks);
                return session;
            },
            _clock);
    }

    /// <summary>The player of each session, in order.</summary>
    private List<string> StartedIn { get; } = [];
    private List<PlaybackTracks> StartedWith { get; } = [];

    [Fact]
    public async Task Play_UsesTheSavedTracksExceptForAOneTimeChoice()
    {
        var id = AddFile("Movie (2020).mkv");
        var defaults = new PlaybackTracks("uk", PlaybackTracks.Off);
        var once = new PlaybackTracks("ja", "en");
        _settings.Update(s => s with { PlaybackTracks = defaults });

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None, tracks: once);
        await _service.PlayControlledAsync(id, TimeSpan.Zero, paused: true, CancellationToken.None);
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Assert.Equal([once, defaults, defaults], StartedWith);
        Assert.Equal(defaults, _settings.Load().PlaybackTracks);
    }

    [Fact]
    public async Task Play_InAPlayerPickedForThisStart_UsesIt_AndTheChosenOneNextTime()
    {
        var id = AddFile("Movie (2020).mkv");

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None, "vlc");
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Assert.Equal(["vlc", "mpv"], StartedIn);
    }

    [Fact]
    public async Task Play_InAPlayerThatIsNotInstalled_StartsNothing_AndSaysSo()
    {
        var id = AddFile("Movie (2020).mkv");

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None, "winamp");

        Assert.Empty(Sessions);
        Assert.Contains(_hub.Recent, e => e.Message == "Player not found");
    }

    // How long a wait that should end is given before the test fails.
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private List<FakePlayerSession> Sessions { get; } = [];

    private FakePlayerSession Session => Sessions[^1];

    public void Dispose()
    {
        _library.Dispose();
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Resume_PassesSavedPosition()
    {
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 600, Hour);

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        var start = Assert.Single(Session.Starts);
        Assert.Equal(_library.PathOf("Movie (2020).mkv"), start.FilePath);
        Assert.Equal(TimeSpan.FromSeconds(600), start.StartAt);
    }

    [Theory]
    [InlineData(true, true, false)] // watched: the saved position no longer counts
    [InlineData(true, false, true)] // asked to start over
    [InlineData(false, false, false)] // nothing saved
    public async Task Play_StartsFromZero(bool saved, bool watched, bool fromStart)
    {
        var id = AddFile("Movie (2020).mkv");
        if (saved) _progress.Save(Owner, id, 600, Hour);
        if (watched) _progress.SetWatched(Owner, id, true);

        await _service.PlayAsync(id, fromStart, CancellationToken.None);

        Assert.Null(Assert.Single(Session.Starts).StartAt);
    }

    [Fact]
    public async Task PositionEvents_Persist()
    {
        var id = await Play("Movie (2020).mkv");

        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        AssertProgress(id, 300, Hour);

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(7)));
        Session.Raise(new PlaybackEvent.Paused());
        AssertProgress(id, 420, Hour);

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(8)));
        Session.Raise(new PlaybackEvent.Closed());
        AssertProgress(id, 480, Hour);
        Assert.False(_progress.Get(Owner, id)!.Watched);
    }

    [Fact]
    public async Task PlayingBeforeLoaded_StillSaves()
    {
        // mpv raises Playing before Loaded.
        var id = await Play("Movie (2020).mkv");

        Session.Raise(new PlaybackEvent.Playing());
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Paused());

        AssertProgress(id, 300, Hour);
    }

    [Fact]
    public async Task Ended_MarksWatched()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        // Short of 90%, but inside the last 10% + 15 s that the end of a film is allowed to skip (credits).
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(5390)));
        Assert.False(_progress.Get(Owner, id)!.Watched);

        Session.Raise(new PlaybackEvent.Ended());

        Assert.True(_progress.Get(Owner, id)!.Watched);
    }

    // A scan can drop the row while the player runs. The owner gets a message, and the player's event thread carries on.
    [Fact]
    public async Task Ended_OnADeletedFile_SaysProgressWasNotSaved()
    {
        var id = await Play("Movie (2020).mkv");
        using (var connection = _db.Open())
        {
            connection.Execute("DELETE FROM files WHERE id = @id", new { id });
        }

        Session.Raise(new PlaybackEvent.Ended());

        Assert.Single(_hub.Recent, e => e.Message == "Couldn't save progress");
    }

    [Fact]
    public async Task Ended_WithoutKnownPosition_MarksWatched()
    {
        var id = await Play("Movie (2020).mkv");

        Session.Raise(new PlaybackEvent.Ended());

        Assert.True(_progress.Get(Owner, id)!.Watched);
    }

    [Fact]
    public async Task Ended_AfterAnEarlyStop_SavesThePositionOnly()
    {
        // VLC raises Ended when the user presses Stop.
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(600)));

        Session.Raise(new PlaybackEvent.Ended());

        AssertProgress(id, 600, Hour);
        Assert.False(_progress.Get(Owner, id)!.Watched);
    }

    [Fact]
    public async Task NinetyPercent_MarksWatched()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(0.9 * Hour)));

        Assert.True(_progress.Get(Owner, id)!.Watched);
    }

    [Fact]
    public async Task EightyNinePercent_NotWatched()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(0.89 * Hour)));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.False(_progress.Get(Owner, id)!.Watched);
    }

    [Fact]
    public async Task Failed_DoesNotOverwriteProgress()
    {
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 500, Hour);
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.Zero));
        Session.Raise(new PlaybackEvent.Failed("MPC-HC couldn't open the file"));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(30))); // nothing follows Failed, but be safe

        AssertProgress(id, 500, Hour);
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(ActivityLevel.Warning, entry.Level);
        Assert.Equal("MPC-HC couldn't open the file", entry.Message);
        Assert.Null(_hub.Current.PlayerName);
    }

    [Fact]
    public async Task ResumeSeekNotLandedYet_DoesNotOverwriteSavedPosition()
    {
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 500, Hour);
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.Zero));
        Session.Raise(new PlaybackEvent.Paused());
        AssertProgress(id, 500, Hour);

        // Once the seek lands and the player reports real positions, they are saved.
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(502)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(0.5))); // the viewer jumped back to the start
        Session.Raise(new PlaybackEvent.Closed());
        AssertProgress(id, 0.5, Hour);
    }

    [Fact]
    public async Task Closed_IsFinal()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        Session.Raise(new PlaybackEvent.Closed());

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(9)));
        Session.Raise(new PlaybackEvent.Ended());

        AssertProgress(id, 300, 0);
        Assert.False(_progress.Get(Owner, id)!.Watched);
    }

    [Fact]
    public async Task PlayerName_ShownWhilePlaying()
    {
        await Play("Movie (2020).mkv");
        Assert.Equal("mpv", _hub.Current.PlayerName);

        Session.Raise(new PlaybackEvent.Closed());

        Assert.Null(_hub.Current.PlayerName);
    }

    [Theory]
    [InlineData(false)] // flagged missing by the last scan
    [InlineData(true)] // deleted since the last scan
    public async Task MissingFile_LogsFileMissing_DoesNotStartPlayer(bool goneFromDisk)
    {
        var id = AddFile("Movie (2020).mkv", missing: !goneFromDisk);
        if (goneFromDisk) _library.Delete("Movie (2020).mkv");

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        AssertFileMissing("Movie (2020).mkv");
    }

    [Fact]
    public async Task UnknownFile_LogsFileMissing_DoesNotStartPlayer()
    {
        await _service.PlayAsync(999, fromStart: false, CancellationToken.None);

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(ActivityLevel.Warning, entry.Level);
        Assert.StartsWith("File missing", entry.Message);
        Assert.Empty(Sessions);
    }

    [Fact]
    public async Task NoPlayer_LogsPlayerNotFound()
    {
        var id = AddFile("Movie (2020).mkv");
        _playerInstalled = false;

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Assert.Contains(_hub.Recent, e => e.Level == ActivityLevel.Warning && e.Message == "Player not found: mpv");
        Assert.Empty(Sessions);
        Assert.Null(_hub.Current.PlayerName);
    }

    // ---- Waiting for the player to open ----

    [Fact]
    public async Task WaitUntilOpen_LastsUntilThePlayersFirstReport()
    {
        await _service.PlayAsync(AddFile("Movie (2020).mkv"), fromStart: false, CancellationToken.None);

        var open = _service.WaitUntilOpenAsync(CancellationToken.None);
        _clock.Advance(WatchRules.ProgramOpens * 2); // a slow start
        Assert.False(open.IsCompleted);
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));

        await open.WaitAsync(Patience, TestContext.Current.CancellationToken);
        Assert.True(_service.WaitUntilOpenAsync(CancellationToken.None).IsCompleted); // and stays open
    }

    [Theory]
    [InlineData("closed")]
    [InlineData("failed")]
    [InlineData("stopped")]
    [InlineData("replaced")]
    public async Task WaitUntilOpen_EndsWithThePlayer(string how)
    {
        await _service.PlayAsync(AddFile("Movie (2020).mkv"), fromStart: false, CancellationToken.None);
        var open = _service.WaitUntilOpenAsync(CancellationToken.None);
        Assert.False(open.IsCompleted);

        if (how == "closed") Session.Raise(new PlaybackEvent.Closed());
        else if (how == "failed") Session.Raise(new PlaybackEvent.Failed("mpv closed right after starting"));
        else if (how == "stopped") await _service.StopAsync(closePlayer: true, CancellationToken.None);
        else await _service.PlayAsync(AddFile("Other (2021).mkv"), fromStart: false, CancellationToken.None);

        await open.WaitAsync(Patience, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("mpv", 15)]
    [InlineData("custom", 3)] // it never reports, so there is less to wait for
    public async Task WaitUntilOpen_GivesUpOnAPlayerThatSaysNothing(string player, int seconds)
    {
        _settings.Save(new AppSettings { DefaultPlayerId = player, CustomPlayerPath = @"C:\Tools\viewer.exe" });
        await _service.PlayAsync(AddFile("Movie (2020).mkv"), fromStart: false, CancellationToken.None);

        var open = _service.WaitUntilOpenAsync(CancellationToken.None);
        _clock.Advance(TimeSpan.FromSeconds(seconds - 1));
        Assert.False(open.IsCompleted);
        _clock.Advance(TimeSpan.FromSeconds(1));

        await open.WaitAsync(Patience, TestContext.Current.CancellationToken);
        Assert.True(_service.WaitUntilOpenAsync(CancellationToken.None).IsCompleted); // counted from the start, not from the call
    }

    [Fact]
    public void WaitUntilOpen_WithNothingPlaying_IsOverAtOnce() =>
        Assert.True(_service.WaitUntilOpenAsync(CancellationToken.None).IsCompletedSuccessfully);

    [Fact]
    public async Task LaunchOnly_AsksFinished()
    {
        _settings.Save(new AppSettings { DefaultPlayerId = "custom", CustomPlayerPath = @"C:\Tools\viewer.exe" });
        var id = AddFile("Movie (2020).mkv");
        var asked = new List<(int FileId, string Title)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);
        Assert.Empty(asked);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Equal([(id, "Movie")], asked);
        Assert.Null(_hub.Current.PlayerName);
        Assert.Null(_progress.Get(Owner, id));

        _service.AnswerFinished(id, finished: true);
        Assert.True(_progress.Get(Owner, id)!.Watched);

        _service.AnswerFinished(id, finished: false);
        Assert.False(_progress.Get(Owner, id)!.Watched);
    }

    [Fact]
    public async Task LaunchOnly_AfterAFileThatCouldNotStart_AsksAboutTheFileThatWasPlaying()
    {
        _settings.Save(new AppSettings { DefaultPlayerId = "custom", CustomPlayerPath = @"C:\Tools\viewer.exe" });
        var playing = AddFile("Movie (2020).mkv");
        var missing = AddFile("Other (2021).mkv", missing: true);
        var asked = new List<(int FileId, string Title)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await _service.PlayAsync(playing, fromStart: false, CancellationToken.None);

        await _service.PlayAsync(missing, fromStart: false, CancellationToken.None); // returns without starting: the first player stays

        _clock.Advance(TimeSpan.FromMinutes(1));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Equal([(playing, "Movie")], asked);
    }

    [Fact]
    public async Task TrackingPlayer_DoesNotAskFinished()
    {
        var asked = new List<(int, string)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));

        Session.Raise(new PlaybackEvent.Closed());

        Assert.Empty(asked);
        Assert.Empty(_hub.Recent);
    }

    // The player opened the file and never connected back: nothing was saved, and nobody else will say so.
    [Theory]
    [InlineData("mpc-hc", "MPC-HC", "Run MPC-HC and ReelCabin with the same rights")]
    [InlineData("vlc", "VLC", "VLC's web interface")]
    [InlineData("mpv", "mpv", "Choose another player in Settings.")]
    public async Task TrackingPlayer_ThatReportedNothing_SaysSo_AndAsksFinished(string playerId, string name, string check)
    {
        _settings.Save(new AppSettings { DefaultPlayerId = playerId });
        var asked = new List<(int, string)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        var id = await Play("Movie (2020).mkv");

        _clock.Advance(TimeSpan.FromMinutes(1));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Equal([(id, "Movie")], asked);
        Assert.True(_service.EndedWithNews);
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal((ActivityLevel.Warning, $"{name} reported no progress"), (entry.Level, entry.Message));
        Assert.StartsWith("Your position wasn't saved. ", entry.Hint);
        Assert.Contains(check, entry.Hint);
        Assert.Null(_progress.Get(Owner, id));
    }

    [Fact]
    public async Task TrackingPlayer_ClosedRightAfterOpening_LogsNothing_AndDoesNotAskFinished()
    {
        var asked = new List<(int, string)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await Play("Movie (2020).mkv");

        _clock.Advance(TimeSpan.FromSeconds(5));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Empty(asked);
        Assert.Empty(_hub.Recent);
        Assert.False(_service.EndedWithNews);
    }

    [Fact]
    public async Task TrackingPlayer_ThatReportedNothing_ClosedTooSoonToFinish_SaysSo_ButDoesNotAskFinished()
    {
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 0, Hour);
        var asked = new List<(int, string)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        _clock.Advance(TimeSpan.FromMinutes(2));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Empty(asked);
        Assert.True(_service.EndedWithNews);
        Assert.Single(_hub.Recent, e => e.Message == "mpv reported no progress");
    }

    [Fact]
    public async Task LaunchOnly_ClosedRightAfterOpening_DoesNotAskFinished()
    {
        _settings.Save(new AppSettings { DefaultPlayerId = "custom", CustomPlayerPath = @"C:\Tools\viewer.exe" });
        var id = AddFile("Movie (2020).mkv");
        var asked = new List<(int, string)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        _clock.Advance(TimeSpan.FromSeconds(5));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Empty(asked);
        Assert.False(_service.EndedWithNews);
    }

    [Fact]
    public async Task LaunchOnly_ClosedTooSoonToFinish_DoesNotAskFinished()
    {
        _settings.Save(new AppSettings { DefaultPlayerId = "custom", CustomPlayerPath = @"C:\Tools\viewer.exe" });
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 0, Hour);
        var asked = new List<(int, string)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        _clock.Advance(TimeSpan.FromMinutes(5));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Empty(asked);
        Assert.False(_service.EndedWithNews);
    }

    [Fact]
    public async Task LaunchOnly_ResumedNearEnd_AsksFinishedAfterShortWatch()
    {
        _settings.Save(new AppSettings { DefaultPlayerId = "custom", CustomPlayerPath = @"C:\Tools\viewer.exe" });
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 5300, Hour);
        var asked = new List<(int, string)>();
        _service.AskFinished += (file, title) => asked.Add((file, title));
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        _clock.Advance(TimeSpan.FromMinutes(1));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Equal([(id, "Movie")], asked);
        Assert.True(_service.EndedWithNews);
    }

    [Fact]
    public async Task APlayerThatStopsReporting_IsOneEntry_ThatLeavesWhenAPlayerIsHeardAgain()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));

        Session.Raise(new PlaybackEvent.ReportingStopped());
        Session.Raise(new PlaybackEvent.ReportingStopped());

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal((ActivityLevel.Warning, "mpv stopped reporting progress"), (entry.Level, entry.Message));
        Assert.Equal("Your position is saved up to this point. To save the rest, close mpv and press Play again.", entry.Hint);
        Assert.Equal("mpv", _service.CurrentPlayer); // the player is still there, and its exit still ends the session
        AssertProgress(id, 300, Hour);

        await Play("Other (2021).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));

        Assert.Empty(_hub.Recent);
    }

    [Fact]
    public async Task AFollowedPlayerThatStopsReporting_SaysItIsLookedForAgain()
    {
        var mpv = new FakeAttachableSession("mpv");
        await _service.AttachAsync(mpv, CancellationToken.None);

        mpv.Raise(new PlaybackEvent.ReportingStopped());

        Assert.Equal(
            "Your position is saved up to this point. ReelCabin looks for mpv again in a few seconds.",
            Assert.Single(_hub.Recent).Hint);
    }

    // The row went while the player moved on: the outgoing file's last position is the save that fails.
    [Fact]
    public async Task FileChanged_WhenTheLeftFileCannotBeSaved_SaysProgressWasNotSaved()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        using (var connection = _db.Open())
        {
            connection.Execute("DELETE FROM files WHERE id = @id", new { id });
        }

        Session.Raise(new PlaybackEvent.FileChanged(null));

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(("Couldn't save progress", "Check that the library database is writable"), (entry.Message, entry.Hint));
    }

    [Fact]
    public async Task MultiEpisodeFile_MarksAllEpisodes()
    {
        var id = AddFile("Show S01E01-E02.mkv");
        var episodes = LinkEpisodes(id, 2);
        Assert.Empty(_progress.WatchedEpisodeIds(Owner));
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Session.Raise(new PlaybackEvent.Ended());

        Assert.Equal(episodes, _progress.WatchedEpisodeIds(Owner));
    }

    [Fact]
    public async Task SecondPlay_SavesAndClosesThePreviousSession()
    {
        var first = AddFile("First.mkv");
        var second = AddFile("Second.mkv");
        await _service.PlayAsync(first, fromStart: false, CancellationToken.None);
        var firstSession = Session;
        firstSession.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        firstSession.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        firstSession.Position = TimeSpan.FromMinutes(6);

        await _service.PlayAsync(second, fromStart: false, CancellationToken.None);

        Assert.True(firstSession.Disposed);
        AssertProgress(first, 360, Hour);
        Assert.Equal(2, Sessions.Count);
        Assert.Single(Session.Starts);

        // The old session is final, and the status bar keeps showing the new one.
        firstSession.Raise(new PlaybackEvent.Closed());
        firstSession.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(50)));
        AssertProgress(first, 360, Hour);
        Assert.Equal("mpv", _hub.Current.PlayerName);
    }

    [Fact]
    public async Task StartThrows_LogsAndDoesNotThrow()
    {
        var id = AddFile("Movie (2020).mkv");
        var service = new PlaybackService(_source, _source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub,
            (_, _) => new FakePlayerSession { StartFailure = new IOException("boom") });

        await service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Assert.Contains(_hub.Recent, e => e.Level == ActivityLevel.Warning && e.Message == "Couldn't start mpv");
        Assert.Null(_hub.Current.PlayerName);
    }

    [Fact]
    public async Task DisposeService_SavesTheOpenSession()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Position = TimeSpan.FromMinutes(12);

        await _service.DisposeAsync();

        AssertProgress(id, 720, Hour);
        Assert.True(Session.Disposed);
    }

    [Fact]
    public async Task MpcHcMovesToAnotherFile_FollowsIt_AndKeepsTheFirstOnesProgress()
    {
        var transport = new FakeTransport();
        var process = new FakePlayerProcess();
        var service = new PlaybackService(_source, _source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub,
            (player, _) => new MpcHcSession(player, () => transport, _ => process));
        var id = AddFile("Movie (2020).mkv");
        await service.PlayAsync(id, fromStart: false, CancellationToken.None);
        transport.Receive(MpcApi.CMD_CONNECT, "4660");
        transport.Receive(MpcApi.CMD_STATE, "2");
        transport.Receive(MpcApi.CMD_NOWPLAYING, $"Movie|||{_library.PathOf("Movie (2020).mkv")}|{Hour}.000");
        transport.Receive(MpcApi.CMD_NOTIFYSEEK, "300.000");

        var next = AddFile("Next (2021).mkv");
        transport.Receive(MpcApi.CMD_NOWPLAYING, $"Next|||{_library.PathOf("Next (2021).mkv")}|{Hour}.000"); // Next in MPC-HC
        transport.Receive(MpcApi.CMD_NOTIFYSEEK, "120.000");

        await Wait.UntilAsync(() => _progress.Get(Owner, next) is not null, Waiting.Timeout);
        Assert.False(process.CloseRequested);
        Assert.Equal("mpv", _hub.Current.PlayerName);
        AssertProgress(id, 300, Hour);
        AssertProgress(next, 120, Hour);
    }

    [Fact]
    public async Task FileChanged_KeepsTheLeftEpisodeWhereItWas_AndFollowsTheNextOne()
    {
        var first = await Play("First.mkv");
        var second = AddFile("Second.mkv");
        var changes = 0;
        _service.ProgressChanged += () => changes++;
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(Hour * 0.6)));

        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Second.mkv")));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour / 2)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(2)));

        AssertProgress(first, Hour * 0.6, Hour);
        Assert.False(_progress.Get(Owner, first)!.Watched);
        AssertProgress(second, 120, Hour / 2);
        Assert.Equal(1, changes);

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        Session.Raise(new PlaybackEvent.Closed());
        AssertProgress(second, 300, Hour / 2);
        AssertProgress(first, Hour * 0.6, Hour);
    }

    [Fact]
    public async Task FileChanged_AfterTheFirstEnded_LeavesItWatchedAndTheNextNot()
    {
        var first = await Play("First.mkv");
        var second = AddFile("Second.mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(5390)));
        Session.Raise(new PlaybackEvent.Ended());

        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Second.mkv")));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(1)));

        Assert.True(_progress.Get(Owner, first)!.Watched);
        Assert.False(_progress.Get(Owner, second)!.Watched);
    }

    [Fact]
    public async Task FileChanged_ToTheSameFile_ChangesNothing()
    {
        var id = await Play("First.mkv");
        var changes = 0;
        _service.ProgressChanged += () => changes++;
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));

        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("first.MKV"))); // Windows ignores case
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(6)));

        AssertProgress(id, 360, Hour);
        Assert.Equal(0, changes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData(@"D:\Elsewhere\Not In Library.mkv")]
    public async Task FileChanged_ToNothingOrToAFileOutsideTheLibrary_StopsSaving_UntilALibraryFileComes(string? path)
    {
        var first = await Play("First.mkv");
        var second = AddFile("Second.mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(20)));

        Session.Raise(new PlaybackEvent.FileChanged(path));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(100)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(50)));
        Session.Raise(new PlaybackEvent.Ended());

        AssertProgress(first, 1200, Hour);
        Assert.Null(_progress.Get(Owner, second));
        Assert.Equal("mpv", _service.CurrentPlayer);

        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Second.mkv")));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(3)));

        AssertProgress(second, 180, Hour);
    }

    [Fact]
    public async Task FileChanged_ToAnEpisodeWithSavedProgress_KeepsItUntilThePlayerPassesIt()
    {
        await Play("First.mkv");
        var second = AddFile("Second.mkv");
        _progress.Save(Owner, second, 1800, Hour);

        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Second.mkv")));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(0.5)));
        AssertProgress(second, 1800, Hour);

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(30)));
        AssertProgress(second, 30, Hour);
    }

    [Fact]
    public async Task Attach_FollowsTheFileThePlayerHasOpen_AndSavesItsProgress()
    {
        var id = AddFile("First.mkv");
        var session = new FakeAttachableSession("mpv")
        {
            RaiseOnAttach = new PlaybackEvent.FileChanged(_library.PathOf("First.mkv")),
        };

        Assert.True(await _service.AttachAsync(session, CancellationToken.None));
        Assert.Equal("mpv", _service.CurrentPlayer);
        Assert.Equal("mpv", _hub.Current.PlayerName);

        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(10)));
        AssertProgress(id, 600, Hour);

        session.Raise(new PlaybackEvent.Closed());

        Assert.Null(_service.CurrentPlayer);
        await Wait.UntilAsync(() => session.Disposed, Waiting.Timeout);
    }

    [Fact]
    public async Task Attach_ThenTheViewerMovesOn_SavesBothEpisodes()
    {
        var first = AddFile("First.mkv");
        var second = AddFile("Second.mkv");
        var session = new FakeAttachableSession { RaiseOnAttach = new PlaybackEvent.FileChanged(_library.PathOf("First.mkv")) };
        await _service.AttachAsync(session, CancellationToken.None);
        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(Hour * 0.6)));

        session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Second.mkv")));
        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(4)));

        AssertProgress(first, Hour * 0.6, Hour);
        AssertProgress(second, 240, Hour);
    }

    [Fact]
    public async Task Attach_PlayerOpenWithAFileOutsideTheLibrary_SavesNothing_UntilALibraryFileComes()
    {
        var id = AddFile("First.mkv");
        var session = new FakeAttachableSession { RaiseOnAttach = new PlaybackEvent.FileChanged(@"D:\Elsewhere\Other.mkv") };
        await _service.AttachAsync(session, CancellationToken.None);
        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(10)));
        Assert.Null(_progress.Get(Owner, id));

        session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("First.mkv")));
        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(2)));

        AssertProgress(id, 120, Hour);
    }

    [Theory]
    [InlineData(false)] // no player there to attach to
    [InlineData(true)] // the attach itself throws
    public async Task Attach_Fails_ReturnsFalse_AndDisposesTheSession(bool attachThrows)
    {
        var session = attachThrows
            ? new FakeAttachableSession { AttachFailure = new InvalidOperationException("boom") }
            : new FakeAttachableSession(answers: false);

        Assert.False(await _service.AttachAsync(session, CancellationToken.None));

        Assert.True(session.Disposed);
        Assert.Null(_service.CurrentPlayer);
        Assert.Null(_hub.Current.PlayerName);
    }

    [Fact]
    public async Task Attach_WhileAPlayerIsFollowed_ReturnsFalse_WithoutTouchingIt()
    {
        await Play("First.mkv");
        var session = new FakeAttachableSession();

        Assert.False(await _service.AttachAsync(session, CancellationToken.None));

        Assert.Equal(0, session.AttachCalls);
        Assert.True(session.Disposed);
        Assert.Equal("mpv", _service.CurrentPlayer);
        Assert.False(Session.Disposed);
    }

    [Fact]
    public async Task Play_WhileAttached_SavesThePositionAndLetsGoOfThePlayer()
    {
        var id = AddFile("First.mkv");
        var other = AddFile("Other.mkv");
        var session = new FakeAttachableSession { RaiseOnAttach = new PlaybackEvent.FileChanged(_library.PathOf("First.mkv")) };
        await _service.AttachAsync(session, CancellationToken.None);
        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Position = TimeSpan.FromMinutes(30);

        await _service.PlayAsync(other, fromStart: false, CancellationToken.None);

        AssertProgress(id, 1800, Hour);
        Assert.True(session.Disposed);
        Assert.Single(Session.Starts);
    }

    [Fact]
    public async Task Stop_AfterAFileChange_SavesTheNewFilesPosition()
    {
        var first = await Play("First.mkv");
        var second = AddFile("Second.mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(10)));
        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Second.mkv")));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Position = TimeSpan.FromMinutes(15);

        await _service.StopAsync(closePlayer: false, CancellationToken.None);

        AssertProgress(first, 600, Hour);
        AssertProgress(second, 900, Hour);
    }

    [Theory]
    [InlineData(true)] // closes the player
    [InlineData(false)] // leaves it open
    public async Task Stop_SavesThePosition_ThenClosesOrDetachesThePlayer(bool closePlayer)
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Position = TimeSpan.FromMinutes(12);
        Assert.Equal("mpv", _service.CurrentPlayer);

        await _service.StopAsync(closePlayer, CancellationToken.None);

        AssertProgress(id, 720, Hour);
        Assert.True(Session.Disposed);
        Assert.Equal(!closePlayer, Session.Detached);
        Assert.Null(_service.CurrentPlayer);
        Assert.Null(_hub.Current.PlayerName);
    }

    [Fact]
    public async Task SavePosition_KeepsTheSessionGoing()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Position = TimeSpan.FromMinutes(12);

        await _service.SavePositionAsync(CancellationToken.None);

        AssertProgress(id, 720, Hour);
        Assert.False(Session.Disposed);
        Assert.Equal("mpv", _service.CurrentPlayer);
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(13)));
        AssertProgress(id, 780, Hour);
    }

    [Fact]
    public async Task NothingPlaying_HasNoCurrentPlayer_AndStopDoesNothing()
    {
        Assert.Null(_service.CurrentPlayer);

        await _service.SavePositionAsync(CancellationToken.None);
        await _service.StopAsync(closePlayer: false, CancellationToken.None);

        Assert.Empty(Sessions);
    }

    [Fact]
    public async Task SecondPlay_ThatCannotCreateItsSession_ClearsThePlayerName()
    {
        var first = AddFile("First.mkv");
        var second = AddFile("Second.mkv");
        var calls = 0;
        var service = new PlaybackService(_source, _source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub,
            (_, _) => ++calls == 1 ? new FakePlayerSession() : throw new ArgumentException("bad player"));
        await service.PlayAsync(first, fromStart: false, CancellationToken.None);
        Assert.Equal("mpv", _hub.Current.PlayerName);

        await service.PlayAsync(second, fromStart: false, CancellationToken.None);

        Assert.Null(_hub.Current.PlayerName);
        Assert.Null(service.CurrentPlayer);
    }

    [Fact]
    public async Task ProgressChanged_WhenASessionEnds()
    {
        var changes = 0;
        _service.ProgressChanged += () => Interlocked.Increment(ref changes);
        await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));

        Session.Raise(new PlaybackEvent.Closed());

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task ProgressChanged_WhenAFileBecomesWatched()
    {
        var changes = 0;
        _service.ProgressChanged += () => Interlocked.Increment(ref changes);
        await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        Assert.Equal(0, changes);

        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(Hour * 0.95)));

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task ProgressChanged_WhenAStopSavesTheLastPosition()
    {
        var changes = 0;
        _service.ProgressChanged += () => Interlocked.Increment(ref changes);
        await Play("Movie (2020).mkv");
        Session.Position = TimeSpan.FromMinutes(12);

        await _service.StopAsync(closePlayer: true, CancellationToken.None);

        Assert.Equal(1, changes);
    }

    [Fact]
    public void ProgressChanged_WhenTheViewerAnswersFinished()
    {
        var id = AddFile("Movie (2020).mkv");
        var changes = 0;
        _service.ProgressChanged += () => Interlocked.Increment(ref changes);

        _service.AnswerFinished(id, finished: true);

        Assert.Equal(1, changes);
    }

    [Fact]
    public async Task Replay_SameFile_ResumesFromPositionTheStopSaved()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Position = TimeSpan.FromMinutes(12);

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Assert.Equal(TimeSpan.FromMinutes(12), Assert.Single(Session.Starts).StartAt);
    }

    [Fact]
    public async Task Replay_StopCrossesWatchedThreshold_StartsFromBeginning()
    {
        var id = await Play("Movie (2020).mkv");
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(10)));
        Session.Position = TimeSpan.FromSeconds(Hour * 0.95);

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);

        Assert.True(_progress.Get(Owner, id)!.Watched);
        Assert.Null(Assert.Single(Session.Starts).StartAt);
    }

    // ---- Preview: a file that needs review or an extra, opened to see what it is ----

    [Theory]
    [InlineData("review")]
    [InlineData("not_media")]
    public async Task Preview_KeepsNothing_FromStartToEnd(string status)
    {
        var id = AddFile("Unknown.mkv", status: status);
        _progress.Save(Owner, id, 500, Hour); // from before, kept as it is
        var asked = 0;
        _service.AskFinished += (_, _) => asked++;
        var heard = new List<int?>();
        _service.NowPlayingChanged += heard.Add;

        await _service.PreviewAsync(id, CancellationToken.None);
        Assert.Null(Session.Starts.Single().StartAt);
        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Unknown.mkv")));
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(Hour * 0.95)));
        Session.Raise(new PlaybackEvent.Paused());
        await _service.SavePositionAsync(CancellationToken.None);
        Session.Raise(new PlaybackEvent.Ended());
        _clock.Advance(TimeSpan.FromHours(1));
        Session.Raise(new PlaybackEvent.Closed());

        AssertProgress(id, 500, Hour);
        Assert.False(_progress.Get(Owner, id)!.Watched);
        Assert.Equal(0, asked);
        Assert.Empty(heard);
        Assert.Empty(_hub.Recent);
    }

    [Theory]
    [InlineData("mpv")]
    [InlineData("custom")]
    public async Task Preview_InAPlayerThatReportsNothing_AsksAndLogsNothing(string player)
    {
        _settings.Save(new AppSettings { DefaultPlayerId = player, CustomPlayerPath = @"C:\Tools\viewer.exe" });
        var asked = 0;
        _service.AskFinished += (_, _) => asked++;

        await _service.PreviewAsync(AddFile("Unknown.mkv", status: "review"), CancellationToken.None);
        _clock.Advance(TimeSpan.FromHours(1));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Equal(0, asked);
        Assert.Empty(_hub.Recent);
    }

    // The player stays open and is found by the watcher, as one opened without ReelCabin is.
    [Fact]
    public async Task Preview_ThenFollowedByTheWatcher_StillKeepsNothing_UntilPlayed()
    {
        var id = AddFile("Unknown.mkv", status: "review");
        await _service.PreviewAsync(id, CancellationToken.None);
        await _service.StopAsync(closePlayer: false, CancellationToken.None);

        var session = new FakeAttachableSession { RaiseOnAttach = new PlaybackEvent.FileChanged(_library.PathOf("Unknown.mkv")) };
        await _service.AttachAsync(session, CancellationToken.None);
        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(10)));
        Assert.Null(_progress.Get(Owner, id));

        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(12)));
        AssertProgress(id, 720, Hour);
    }

    // The player goes on to the next file in the folder by itself.
    [Fact]
    public async Task Preview_WhenThePlayerMovesOn_SkipsFilesInReview_AndFollowsAKnownOne()
    {
        var other = AddFile("Other unknown.mkv", status: "review");
        var known = AddFile("Known.mkv");
        await _service.PreviewAsync(AddFile("Unknown.mkv", status: "review"), CancellationToken.None);

        foreach (var name in (string[])["Other unknown.mkv", "Known.mkv"])
        {
            Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf(name)));
            Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
            Session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(10)));
        }

        Assert.Null(_progress.Get(Owner, other));
        AssertProgress(known, 600, Hour);
    }

    private async Task<int> Play(string relPath)
    {
        var id = AddFile(relPath);
        await _service.PlayAsync(id, fromStart: false, CancellationToken.None);
        return id;
    }

    private int AddFile(string relPath, bool missing = false, string status = "matched")
    {
        _library.File(relPath);
        const string json =
            """{"Kind":"Movie","Title":"Movie","Year":2020,"Season":null,"Episodes":[],"EpisodeTitles":[],"ShowFolder":null,"TmdbId":null,"ImdbId":null}""";
        using var connection = _db.Open();
        return connection.ExecuteScalar<int>(
            """
            INSERT INTO files(folder_id, rel_path, size, mtime, first_seen, missing, parsed_json, status)
            VALUES (@folderId, @relPath, 1, 1, '2026-01-01', @missing, @json, @status);
            SELECT last_insert_rowid()
            """,
            new { folderId = _folderId, relPath, missing = missing ? 1 : 0, json, status });
    }

    private List<int> LinkEpisodes(int fileId, int count)
    {
        using var connection = _db.Open();
        connection.Execute("INSERT INTO titles(kind, name) VALUES ('show', 'Show')");
        var titleId = connection.ExecuteScalar<int>("SELECT last_insert_rowid()");
        var ids = new List<int>();
        for (var number = 1; number <= count; number++)
        {
            connection.Execute("INSERT INTO episodes(title_id, season, number) VALUES (@titleId, 1, @number)", new { titleId, number });
            var episodeId = connection.ExecuteScalar<int>("SELECT last_insert_rowid()");
            connection.Execute("INSERT INTO file_episodes(file_id, episode_id) VALUES (@fileId, @episodeId)", new { fileId, episodeId });
            ids.Add(episodeId);
        }

        return ids;
    }

    private void AssertProgress(int fileId, double position, double duration)
    {
        var saved = _progress.Get(Owner, fileId);
        Assert.NotNull(saved);
        Assert.Equal(position, saved.PositionS, 3);
        Assert.Equal(duration, saved.DurationS, 3);
    }

    private void AssertFileMissing(string name)
    {
        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(ActivityLevel.Warning, entry.Level);
        Assert.Equal($"File missing: {name}", entry.Message);
        Assert.Equal("Reconnect the drive or rescan the folder", entry.Hint);
        Assert.Empty(Sessions);
        Assert.Null(_hub.Current.PlayerName);
    }
    // The server's refusal already reads as words, and it is the only reason the viewer gets.
    [Fact]
    public async Task ARefusalFromTheServer_IsLoggedWithItsReason()
    {
        var refusing = new RefusingSource(new ApiException(ApiErrorCode.Disabled));
        var service = new PlaybackService(refusing, _source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub, (_, _) => new FakePlayerSession());

        await service.PlayAsync(1, fromStart: false, CancellationToken.None);

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(("Couldn't open this file", "This account is disabled."), (entry.Message, entry.Hint));
    }

    // Whoever supplies the files knows what their viewer can do about a missing one.
    [Fact]
    public async Task AMissingFile_GetsTheHintOfItsSource()
    {
        var refusing = new RefusingSource(null);
        var service = new PlaybackService(refusing, _source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub, (_, _) => new FakePlayerSession());

        await service.PlayAsync(1, fromStart: false, CancellationToken.None);

        var entry = Assert.Single(_hub.Recent);
        Assert.Equal(("File missing", "Ask whoever has it"), (entry.Message, entry.Hint));
    }

    [Fact]
    public async Task PlayControlled_StartsAtTheGivenPosition_Paused()
    {
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 600, Hour);
        Assert.True(_service.CanControlChosenPlayer);

        var player = await _service.PlayControlledAsync(id, TimeSpan.FromSeconds(1234), paused: true, CancellationToken.None);

        Assert.Same(Session, player);
        Assert.Equal((_library.PathOf("Movie (2020).mkv"), (TimeSpan?)TimeSpan.FromSeconds(1234), (bool?)true), Assert.Single(Session.Starts));

        // Until the start position lands the player may still say 0, which isn't progress. After that it saves as usual.
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.Zero));
        AssertProgress(id, 600, Hour);
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(1240)));
        AssertProgress(id, 1240, Hour);
    }

    [Fact]
    public async Task PlayControlled_FromTheStart_SavesAtOnce()
    {
        var id = AddFile("Movie (2020).mkv");
        _progress.Save(Owner, id, 600, Hour);

        await _service.PlayControlledAsync(id, TimeSpan.Zero, paused: true, CancellationToken.None);
        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Position(TimeSpan.FromSeconds(0.5)));

        Assert.Equal((_library.PathOf("Movie (2020).mkv"), (TimeSpan?)null, (bool?)true), Assert.Single(Session.Starts));
        AssertProgress(id, 0.5, Hour);
    }

    [Fact]
    public async Task PlayControlled_CustomPlayer_IsNull_AndLeavesTheOldSessionPlaying()
    {
        var playing = await Play("Movie (2020).mkv");
        var next = AddFile("Next (2021).mkv");
        _settings.Save(new AppSettings { DefaultPlayerId = PlayerDetector.CustomId, CustomPlayerPath = @"C:\Tools\player.exe" });
        Assert.False(_service.CanControlChosenPlayer);

        Assert.Null(await _service.PlayControlledAsync(next, TimeSpan.Zero, paused: true, CancellationToken.None));

        var session = Assert.Single(Sessions);
        Assert.False(session.Disposed);
        Assert.Equal("mpv", _service.CurrentPlayer);
        session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        session.Raise(new PlaybackEvent.Position(TimeSpan.FromMinutes(5)));
        AssertProgress(playing, 300, Hour);
    }

    [Fact]
    public async Task PlayControlled_ThatDoesNotStart_IsNull()
    {
        var id = AddFile("Movie (2020).mkv");
        var service = new PlaybackService(_source, _source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub,
            (_, _) => new FakePlayerSession { StartFailure = new IOException("boom") });

        Assert.Null(await service.PlayControlledAsync(id, TimeSpan.Zero, paused: true, CancellationToken.None));
        Assert.Contains(_hub.Recent, e => e.Message == "Couldn't start mpv");
    }

    [Fact]
    public async Task NowPlayingChanged_FollowsFileChanges()
    {
        var heard = new List<int?>();
        _service.NowPlayingChanged += heard.Add;
        var first = await Play("First.mkv");
        var second = AddFile("Second.mkv");

        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("Second.mkv")));
        Session.Raise(new PlaybackEvent.FileChanged(@"D:\Elsewhere\Not In Library.mkv"));
        Session.Raise(new PlaybackEvent.FileChanged(_library.PathOf("First.mkv")));
        Session.Raise(new PlaybackEvent.Closed());

        Assert.Equal([first, second, null, first, null], heard);
    }

    [Fact]
    public async Task NowPlayingChanged_SaysWhenASessionEnds_AndAnotherStarts()
    {
        var heard = new List<int?>();
        _service.NowPlayingChanged += heard.Add;
        var first = await Play("First.mkv");

        var second = await Play("Second.mkv");
        await _service.StopAsync(closePlayer: false, CancellationToken.None);

        Assert.Equal([first, null, second, null], heard);
    }

    [Fact]
    public async Task IsPlaying_FollowsPause_TheEnd_AndTheNextFile()
    {
        var heard = new List<bool>();
        _service.PlayingChanged += () =>
        {
            if (heard.LastOrDefault() != _service.IsPlaying) heard.Add(_service.IsPlaying);
        };
        await Play("First.mkv");
        Assert.False(_service.IsPlaying); // the player is still opening the file

        Session.Raise(new PlaybackEvent.Loaded(TimeSpan.FromSeconds(Hour)));
        Session.Raise(new PlaybackEvent.Playing());
        Assert.True(_service.IsPlaying);
        Session.Raise(new PlaybackEvent.Paused());
        Assert.False(_service.IsPlaying);
        Session.Raise(new PlaybackEvent.Playing());
        Session.Raise(new PlaybackEvent.Ended());
        Assert.False(_service.IsPlaying);

        Session.Raise(new PlaybackEvent.FileChanged(@"D:\Elsewhere\Not In Library.mkv")); // mpv's next file, still unpaused
        Assert.True(_service.IsPlaying);
        Session.Raise(new PlaybackEvent.FileChanged(null));
        Assert.False(_service.IsPlaying);

        Session.Raise(new PlaybackEvent.Playing());
        Session.Raise(new PlaybackEvent.Closed());
        Assert.False(_service.IsPlaying);
        Assert.Equal([true, false, true, false, true, false, true, false], heard);
    }

    [Fact]
    public async Task WorkPause_HoldsAScanNobodyAskedFor_WhileAFilmPlays()
    {
        var pause = new WorkPause();
        pause.Follow(_service);
        var scanner = new LibraryScanner(_db, _hub);
        var folder = new FolderStore(_db).All().Single();
        await Play("First.mkv");
        await scanner.ScanAsync(folder, CancellationToken.None, pause);

        Session.Raise(new PlaybackEvent.Playing());
        var held = scanner.ScanAsync(folder, CancellationToken.None, pause);
        await scanner.ScanAsync(folder, CancellationToken.None);
        Assert.False(held.IsCompleted);
        Assert.Empty(_hub.Current.FolderScans);

        Session.Raise(new PlaybackEvent.Paused());
        await held.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task WorkPause_LetsGoOfWorkThatIsCancelled_AndOfAllWhenThePlayerCloses()
    {
        var pause = new WorkPause();
        pause.Follow(_service);
        await Play("First.mkv");
        Session.Raise(new PlaybackEvent.Playing());
        using var closing = new CancellationTokenSource();
        var cancelled = pause.WaitAsync(closing.Token);
        var held = pause.WaitAsync(CancellationToken.None);

        await closing.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(held.IsCompleted);

        Session.Raise(new PlaybackEvent.Closed());
        await held.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(pause.WaitAsync(CancellationToken.None).IsCompleted);
    }

    [Fact]
    public async Task IsPlaying_StaysOff_WhenAPausedPlayerOpensAnotherFile()
    {
        await Play("First.mkv");
        Session.Raise(new PlaybackEvent.Playing());
        Session.Raise(new PlaybackEvent.Paused());

        Session.Raise(new PlaybackEvent.FileChanged(@"D:\Elsewhere\Not In Library.mkv"));

        Assert.False(_service.IsPlaying);
    }

    [Fact]
    public async Task IsPlaying_InAProgramThatReportsNothing_LastsUntilItCloses()
    {
        var session = new FakePlayerSession(tracksProgress: false);
        var service = new PlaybackService(_source, _source, new PlayerDetector(_ => true, () => [], _hub), _settings, _hub,
            (_, _) => session);

        await service.PlayAsync(AddFile("Movie (2020).mkv"), fromStart: false, CancellationToken.None);
        Assert.True(service.IsPlaying);

        session.Raise(new PlaybackEvent.Closed());
        Assert.False(service.IsPlaying);
    }

    [Fact]
    public async Task IsPlaying_EndsWithTheSession()
    {
        await Play("First.mkv");
        Session.Raise(new PlaybackEvent.Playing());
        var after = true;
        _service.PlayingChanged += () => after = _service.IsPlaying;

        await _service.StopAsync(closePlayer: false, CancellationToken.None);

        Assert.False(_service.IsPlaying);
        Assert.False(after);
    }

    /// <summary>A source with no files: it throws <paramref name="refusal"/>, or knows no file when that is null.</summary>
    private sealed class RefusingSource(Exception? refusal) : IPlaybackSource
    {
        public string MissingFileHint => "Ask whoever has it";

        public Task<PlayTarget?> ResolveAsync(int fileId, CancellationToken ct) =>
            refusal is null ? Task.FromResult<PlayTarget?>(null) : Task.FromException<PlayTarget?>(refusal);

        public PlayTarget? FindByLocator(string locator) => null;
    }
}
