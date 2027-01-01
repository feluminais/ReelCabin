using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Players.BuiltIn;

public class BuiltInPlayerTests
{
    private const string Film = @"D:\Films\Film (2024).mkv";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly FakeMpv _mpv = new();
    private readonly PlaybackLog _log = new();
    private readonly ManualClock _clock = new();

    private BuiltInPlayer Player(PlaybackTracks? tracks = null, PlayerTuning? tuning = null, Action<PlayerTuning>? tuned = null,
        params SubtitleFile[] subtitles)
    {
        var player = new BuiltInPlayer(tracks ?? new PlaybackTracks(), tuning ?? new PlayerTuning(), _mpv.Connect,
            subtitlesOf: (_, _) => Task.FromResult<IReadOnlyList<SubtitleFile>>(subtitles), tuned: tuned, time: _clock);
        player.Event += _log.Add;
        return player;
    }

    private async Task<BuiltInPlayer> OpenAsync(BuiltInPlayer player, TimeSpan? startAt = null, bool paused = false)
    {
        await player.StartAsync(Film, startAt, paused, Ct);
        await SentAsync("loadfile");
        _mpv.Load();
        await _log.WaitFor<PlaybackEvent.Loaded>();
        return player;
    }

    private Task SentAsync(string start) => Wait.UntilAsync(() => _mpv.Sent.Exists(sent => sent.StartsWith(start, StringComparison.Ordinal)));

    [Fact]
    public async Task Opens_the_file_at_the_saved_place_and_reports_it()
    {
        await using var player = Player();
        await player.StartAsync(Film, TimeSpan.FromSeconds(1500.5), Ct);
        await SentAsync("loadfile");

        Assert.Equal(
            $"loadfile {Film} replace -1 start=1500.500,demuxer-max-back-bytes=0,stream-buffer-size=4MiB",
            _mpv.Sent.Last(sent => sent.StartsWith("loadfile", StringComparison.Ordinal)));
        Assert.Null(player.Now);
        Assert.True(player.Feed.Buffering);

        _mpv.Load(6000);
        Assert.Equal(new PlayerSnapshot(true, TimeSpan.FromSeconds(1500.5)), player.Now);
        Assert.False(player.Feed.Buffering);
        await _log.WaitFor<PlaybackEvent.Playing>();
        Assert.Equal([new PlaybackEvent.Loaded(TimeSpan.FromSeconds(6000)), new PlaybackEvent.Playing()], _log.All);
    }

    [Fact]
    public async Task Starts_paused_for_a_room()
    {
        await using var player = await OpenAsync(Player(), paused: true);

        Assert.Equal("yes", _mpv.Options["pause"]);
        Assert.Equal(new PlayerSnapshot(false, TimeSpan.Zero), player.Now);
        await _log.WaitFor<PlaybackEvent.Paused>();
        Assert.Empty(_log.OfType<PlaybackEvent.Playing>());
    }

    [Fact]
    public async Task A_position_is_told_once_a_second_and_readable_with_every_frame()
    {
        await using var player = await OpenAsync(Player());
        for (var frame = 0; frame < 48; frame++)
        {
            _mpv.Listener.Number(MpvProperty.TimePos, frame / 24.0);
            Assert.Equal(TimeSpan.FromSeconds(frame / 24.0), player.Position);
            _clock.Advance(TimeSpan.FromSeconds(1 / 24.0));
        }

        await Wait.UntilAsync(() => _log.OfType<PlaybackEvent.Position>().Count >= 2);
        Assert.Equal(2, _log.OfType<PlaybackEvent.Position>().Count);
    }

    [Fact]
    public async Task Moved_comes_four_times_a_second_at_most()
    {
        await using var player = await OpenAsync(Player());
        var moved = 0;
        player.Moved += () => moved++;
        for (var frame = 0; frame < 60; frame++)
        {
            _mpv.Listener.Number(MpvProperty.TimePos, frame / 60.0);
            _clock.Advance(TimeSpan.FromTicks(TimeSpan.TicksPerSecond / 60));
        }

        Assert.InRange(moved, 3, 4);
    }

    [Fact]
    public async Task A_seek_shows_its_target_until_the_film_is_there()
    {
        await using var player = await OpenAsync(Player());
        _mpv.Listener.Number(MpvProperty.TimePos, 100);
        player.Seek(TimeSpan.FromSeconds(3000));

        Assert.Equal("seek 3000.000 absolute+exact", _mpv.Sent[^1]);
        Assert.Equal(TimeSpan.FromSeconds(3000), player.Position);

        // Frames of the old place still arrive.
        _mpv.Listener.Number(MpvProperty.TimePos, 100.04);
        Assert.Equal(TimeSpan.FromSeconds(3000), player.Position);

        _mpv.FinishSeek(3000.02);
        Assert.Equal(TimeSpan.FromSeconds(3000.02), player.Position);
    }

    [Fact]
    public async Task An_earlier_seek_landing_does_not_move_the_position_back()
    {
        await using var player = await OpenAsync(Player());
        player.Seek(TimeSpan.FromSeconds(1000), exact: false);
        Assert.Equal("seek 1000.000 absolute+keyframes", _mpv.Sent[^1]);
        player.Seek(TimeSpan.FromSeconds(2000), exact: false);

        // The first one's end arrives after the second was sent.
        _mpv.Listener.SeekStarted();
        _mpv.Listener.Restarted();
        _mpv.Listener.Number(MpvProperty.TimePos, 998);
        Assert.Equal(TimeSpan.FromSeconds(2000), player.Position);

        _mpv.FinishSeek(1996);
        Assert.Equal(TimeSpan.FromSeconds(1996), player.Position);
    }

    [Fact]
    public async Task A_seek_that_never_ends_stops_hiding_positions()
    {
        await using var player = await OpenAsync(Player());
        player.Seek(TimeSpan.FromSeconds(3000));
        _clock.Advance(TimeSpan.FromSeconds(6));
        _mpv.Listener.Number(MpvProperty.TimePos, 106);
        Assert.Equal(TimeSpan.FromSeconds(106), player.Position);
    }

    [Fact]
    public async Task A_seek_stays_within_the_film_and_one_before_it_opens_is_kept()
    {
        await using var player = Player();
        await player.StartAsync(Film, TimeSpan.FromSeconds(50), Ct);
        await SentAsync("loadfile");
        player.Seek(TimeSpan.FromSeconds(700));
        _mpv.Load(6000);
        Assert.Contains("seek 700.000 absolute+exact", _mpv.Sent);

        player.Seek(TimeSpan.FromSeconds(9000));
        Assert.Equal(TimeSpan.FromSeconds(6000), player.Position);
        player.Seek(TimeSpan.FromSeconds(-5));
        Assert.Equal(TimeSpan.Zero, player.Position);
    }

    [Fact]
    public async Task Playing_after_the_end_starts_over()
    {
        await using var player = await OpenAsync(Player());
        _mpv.Listener.Flag(MpvProperty.Pause, true);
        _mpv.Listener.Flag(MpvProperty.EofReached, true);
        _mpv.Listener.Flag(MpvProperty.EofReached, true);
        await _log.WaitFor<PlaybackEvent.Ended>();
        Assert.True(player.State.Ended);

        _mpv.Clear();
        player.Play();
        Assert.Equal(["seek 0.000 absolute+exact", "pause=no"], _mpv.Sent);
        Assert.Single(_log.OfType<PlaybackEvent.Ended>());
    }

    [Fact]
    public async Task A_frame_step_is_not_told_as_playing()
    {
        await using var player = await OpenAsync(Player());
        await _log.WaitFor<PlaybackEvent.Playing>();
        player.Step(forward: true);
        Assert.False(player.State.Playing);
        Assert.Equal(["pause=yes", "frame-step 1 mute"], _mpv.Sent.TakeLast(2));

        // What was asked for arrives first, then mpv's own play and pause around the frame.
        _mpv.Listener.Flag(MpvProperty.Pause, false);
        Assert.False(player.State.Playing);
        _mpv.Listener.Flag(MpvProperty.Pause, true);
        await _log.WaitFor<PlaybackEvent.Paused>();
        Assert.Single(_log.OfType<PlaybackEvent.Playing>());

        player.Play();
        _mpv.Listener.Flag(MpvProperty.Pause, false);
        Assert.True(player.State.Playing);
    }

    [Fact]
    public async Task Only_what_changed_is_sent()
    {
        PlayerTuning? told = null;
        await using var player = await OpenAsync(Player(tuned: tuning => told = tuning));
        _mpv.Clear();
        player.Tune(player.Tuning with { Volume = 150, Speed = 1.25 });
        Assert.Equal(["speed=1.25", "volume=150"], _mpv.Sent);
        Assert.Equal(150, told!.Volume);

        _mpv.Clear();
        player.Tune(player.Tuning with { ReduceLoudSounds = true });
        player.Tune(player.Tuning with { ReduceLoudSounds = false });
        Assert.StartsWith("af add @loudness:", _mpv.Sent[0], StringComparison.Ordinal);
        Assert.Equal("af remove @loudness", _mpv.Sent[1]);
    }

    [Fact]
    public async Task Values_out_of_range_are_kept_within_it()
    {
        await using var player = Player();
        player.Tune(new PlayerTuning
        {
            Speed = double.NaN, Zoom = 100, Volume = 999, SubtitleScale = 0, SubtitlePosition = -4, AudioDelayS = 0.1 + 0.2, SubtitleDelayS = -0.001,
        });
        Assert.Equal(new PlayerTuning
        {
            Speed = 1, Zoom = 4, Volume = 200, SubtitleScale = 0.5, SubtitlePosition = 0, AudioDelayS = 0.3, SubtitleDelayS = 0,
        }, player.Tuning);
    }

    [Fact]
    public async Task A_room_nudges_the_speed_the_viewer_chose()
    {
        await using var player = await OpenAsync(Player(tuning: new PlayerTuning { Speed = 1.5 }));
        Assert.Equal("1.5", _mpv.Options["speed"]);
        _mpv.Clear();
        await player.NudgeAsync(1.02, Ct);
        await player.NudgeAsync(9, Ct);
        await player.NudgeAsync(1, Ct);
        Assert.Equal(["speed=1.53", "speed=1.575", "speed=1.5"], _mpv.Sent);
        Assert.Equal(1.5, player.Tuning.Speed);
    }

    [Fact]
    public async Task Subtitles_go_above_controls_and_back()
    {
        await using var player = await OpenAsync(Player(tuning: new PlayerTuning { SubtitlePosition = 90 }));
        _mpv.Clear();
        player.CoverBottom(0.125);
        player.CoverBottom(0.125);
        player.CoverBottom(0);
        Assert.Equal(["sub-pos=77", "sub-pos=90"], _mpv.Sent);
        Assert.Equal(90, player.Tuning.SubtitlePosition);
    }

    [Fact]
    public async Task A_lost_stream_opens_again_where_it_was_with_the_same_tracks()
    {
        await using var player = await OpenAsync(Player());
        _mpv.Listener.Text(MpvProperty.TrackList, """[{"id":2,"type":"audio","selected":true},{"id":1,"type":"sub"}]""");
        _mpv.Listener.Number(MpvProperty.TimePos, 1234.5);
        _mpv.Clear();
        player.Reopen();
        Assert.Equal(["pause=no", $"loadfile {Film} replace -1 start=1234.500,demuxer-max-back-bytes=0,stream-buffer-size=4MiB"], _mpv.Sent);
        Assert.Null(player.Now);

        // Lost a second time before it opened: the tracks are gone from mpv's list by then.
        _mpv.Listener.Text(MpvProperty.TrackList, "[]");
        player.Reopen();
        _mpv.Load();
        await SentAsync("sid=no");
        Assert.Contains("aid=2", _mpv.Sent);
        Assert.Equal(TimeSpan.FromSeconds(1234.5), player.Position);
        Assert.Single(_log.OfType<PlaybackEvent.Loaded>());
    }

    [Fact]
    public async Task Another_version_of_the_film_goes_on_where_this_one_was()
    {
        const string Smaller = "http://127.0.0.1:1/a/index.m3u8";
        await using var player = await OpenAsync(Player());
        _mpv.Listener.Text(MpvProperty.TrackList, """[{"id":2,"type":"audio","selected":true},{"id":3,"type":"sub","selected":true}]""");
        _mpv.Listener.Text(MpvProperty.ChapterList, """[{"title":"Opening","time":0},{"title":"The Detail","time":60}]""");
        _mpv.Listener.Number(MpvProperty.TimePos, 1234.5);
        _mpv.Clear();
        var change = player.ReopenAsync(Smaller, null, [new SubtitleFile("http://127.0.0.1:1/a/0.ass", "Signs", "eng")], Ct);
        Assert.Equal(["pause=no", $"loadfile {Smaller} replace -1 start=1234.500,access-references=yes"], _mpv.Sent);
        Assert.False(change.IsCompleted);
        _mpv.Load();
        await change;
        await SentAsync("sid=3");
        Assert.Contains("sub-add http://127.0.0.1:1/a/0.ass auto Signs eng", _mpv.Sent);
        Assert.DoesNotContain(_mpv.Sent, sent => sent.StartsWith("aid=", StringComparison.Ordinal));

        // A converted film has no chapters of its own.
        _mpv.Listener.Text(MpvProperty.ChapterList, "[]");
        Assert.Equal(["Opening", "The Detail"], player.State.Chapters.Select(c => c.Title));

        // One that can't be opened leaves the film as it was.
        _mpv.Clear();
        change = player.ReopenAsync(Film, 2, [], Ct);
        _mpv.Listener.FileEnded("loading failed");
        await Assert.ThrowsAsync<IOException>(() => change);
        Assert.Equal(Smaller, player.File);
        Assert.Equal($"loadfile {Smaller} replace -1 start=1234.500,access-references=yes", _mpv.Sent[^1]);
        _mpv.Load();

        change = player.ReopenAsync(Film, 2, [], Ct);
        var next = player.ReopenAsync(Film, 1, [], Ct);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => change);
        _mpv.Load();
        await next;
        Assert.Contains("aid=1", _mpv.Sent);
        Assert.Equal(Film, player.File);
        Assert.Single(_log.OfType<PlaybackEvent.Loaded>());
        Assert.Empty(_log.OfType<PlaybackEvent.Failed>());
    }

    // The film is open before its subtitle files are there, which takes seconds over a slow connection.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Two_quick_changes_keep_the_subtitle(bool anotherIsPickedBetween)
    {
        const string Smaller = "http://127.0.0.1:1/a/index.m3u8";
        await using var player = await OpenAsync(Player());
        _mpv.Listener.Text(MpvProperty.TrackList, """[{"id":1,"type":"audio","selected":true},{"id":3,"type":"sub","selected":true}]""");
        _mpv.HoldsSubtitles = true;
        SubtitleFile[] inside = [new("http://127.0.0.1:1/a/0.ass", null, "eng")];
        var first = player.ReopenAsync(Smaller, null, inside, Ct);
        _mpv.Load();
        await first;
        _mpv.Listener.Text(MpvProperty.TrackList, """[{"id":1,"type":"audio","selected":true}]""");

        if (anotherIsPickedBetween) player.PickSubtitle(4);
        _mpv.HoldsSubtitles = false;
        _mpv.Clear();
        var second = player.ReopenAsync(Smaller, null, inside, Ct);
        _mpv.Load();
        await second;
        await SentAsync("sid=");
        Assert.Contains(anotherIsPickedBetween ? "sid=4" : "sid=3", _mpv.Sent);
    }

    [Theory]
    [InlineData("uk", null, 3)]
    [InlineData("de", null, 2)]
    [InlineData(PlaybackTracks.On, null, 2)]
    [InlineData(PlaybackTracks.On, "eng", null)]
    [InlineData("uk", "eng", 3)]
    [InlineData("en", "eng", null)]
    [InlineData(null, null, null)]
    [InlineData(PlaybackTracks.Off, null, null)]
    public async Task Subtitle_files_of_a_stream_meet_the_wish_the_film_did_not(string? wish, string? shownByTheFilm, int? picked)
    {
        var shown = shownByTheFilm is null ? "" : $$"""{"id":1,"type":"sub","lang":"{{shownByTheFilm}}","selected":true},""";
        _mpv.TrackList = $$"""[{{shown}}{"id":2,"type":"sub","lang":"pl","external":true},{"id":3,"type":"sub","lang":"ukr","external":true}]""";
        await using var player = await OpenAsync(Player(new PlaybackTracks(Subtitles: wish),
            subtitles: [new SubtitleFile("http://127.0.0.1:1/a/1", null, "pl"), new SubtitleFile("http://127.0.0.1:1/a/2", "signs", "uk")]));

        await SentAsync("sub-add http://127.0.0.1:1/a/2 auto signs uk");
        if (picked is { } id) await SentAsync($"sid={id}");
        else Assert.DoesNotContain(_mpv.Sent, sent => sent.StartsWith("sid=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_subtitle_the_viewer_picked_stays()
    {
        _mpv.TrackList = """[{"id":2,"type":"sub","lang":"uk","external":true}]""";
        var player = Player(new PlaybackTracks(Subtitles: "uk"), subtitles: [new SubtitleFile("http://127.0.0.1:1/a/1", null, "uk")]);
        await player.StartAsync(Film, null, Ct);
        await SentAsync("loadfile");
        player.PickSubtitle(null);
        _mpv.Load();
        await SentAsync("sub-add");
        await player.DisposeAsync();
        Assert.DoesNotContain("sid=2", _mpv.Sent);
    }

    // libmpv doesn't draw lines it reads after the subtitle was picked.
    [Fact]
    public async Task A_subtitle_picked_on_pause_draws_the_picture_again()
    {
        await using var player = await OpenAsync(Player());
        _mpv.Listener.Number(MpvProperty.TimePos, 90.5);
        _mpv.Clear();
        player.PickSubtitle(1);
        Assert.Equal(["sid=1"], _mpv.Sent);

        player.Pause();
        _mpv.Clear();
        player.PickSubtitle(2);
        Assert.Equal(["sid=2", "seek 90.500 absolute+exact"], _mpv.Sent);
        _mpv.FinishSeek(90.5);
        _mpv.Clear();
        Assert.True(await player.AddSubtitleAsync("C:/film.srt"));
        Assert.Equal(["sub-add C:/film.srt select", "seek 90.500 absolute+exact"], _mpv.Sent);
    }

    [Fact]
    public async Task Buffering_is_told_only_while_it_wants_to_play()
    {
        await using var player = await OpenAsync(Player());
        var told = 0;
        player.FeedChanged += () => Interlocked.Increment(ref told);
        _mpv.Listener.Number(MpvProperty.CacheDuration, 0.4);
        _mpv.Listener.Number(MpvProperty.CacheSpeed, 250_000);
        _mpv.Listener.Flag(MpvProperty.PausedForCache, true);
        Assert.Equal(new PlayerFeed(true, 0.4, 250_000), player.Feed);
        Assert.True(player.State.Buffering);

        player.Pause();
        Assert.False(player.Feed.Buffering);
        await Wait.UntilAsync(() => Volatile.Read(ref told) == 2);
    }

    [Fact]
    public async Task A_file_that_can_not_open_fails_once()
    {
        await using var player = Player();
        await player.StartAsync(Film, null, Ct);
        await SentAsync("loadfile");
        _mpv.Listener.FileEnded(null);
        _mpv.Listener.FileEnded("Error -13");
        _mpv.Listener.FileEnded("Error -13");
        await _log.WaitFor<PlaybackEvent.Failed>();
        Assert.True(player.State is { Failed: true, Tried: true });
        Assert.Null(player.Now);
        Assert.Single(_log.All);
    }

    [Fact]
    public async Task Closing_tells_the_last_place_first()
    {
        await using var player = await OpenAsync(Player());
        _mpv.Listener.Number(MpvProperty.TimePos, 40);
        _mpv.Listener.Number(MpvProperty.TimePos, 40.9);
        player.Close();
        await _log.WaitFor<PlaybackEvent.Closed>();
        Assert.Equal([new PlaybackEvent.Position(TimeSpan.FromSeconds(40.9)), new PlaybackEvent.Closed()], _log.All.TakeLast(2));
    }

    [Fact]
    public async Task Closing_before_the_file_opened_still_says_something()
    {
        await using var player = Player();
        await player.StartAsync(Film, null, Ct);
        player.Close();
        await _log.WaitFor<PlaybackEvent.Closed>();
        Assert.Equal([new PlaybackEvent.Paused(), new PlaybackEvent.Closed()], _log.All);
    }

    [Fact]
    public async Task Ending_while_the_window_is_opening_leaves_nothing_behind()
    {
        var asked = new TaskCompletionSource();
        var player = new BuiltInPlayer(new PlaybackTracks(), new PlayerTuning(), _mpv.Connect, _ => asked.TrySetResult());
        var closed = 0;
        player.Closed += () => closed++;
        await player.StartAsync(Film, null, Ct);
        await asked.Task.WaitAsync(Waiting.Timeout, Ct);
        await player.DisposeAsync();
        await player.DisposeAsync();

        Assert.True(_mpv.Disposed);
        Assert.Equal(1, closed);
        Assert.DoesNotContain(_mpv.Sent, sent => sent.StartsWith("loadfile", StringComparison.Ordinal));
        Assert.Null(player.OpenPicture(0, () => { }, () => Task.CompletedTask));
    }

    [Fact]
    public async Task What_is_asked_of_a_player_that_ended_is_answered()
    {
        var player = await OpenAsync(Player());
        await player.DisposeAsync();
        Assert.Empty(await player.AudioDevicesAsync());
        Assert.Equal(new PlayerStats(), await player.StatsAsync());
        player.Play();
        player.Seek(TimeSpan.FromSeconds(5));
        player.Close();
    }

    [Fact]
    public async Task Without_libmpv_it_fails_with_a_message()
    {
        await using var player = new BuiltInPlayer(new PlaybackTracks(), new PlayerTuning(), (_, _) => throw new DllNotFoundException());
        player.Event += _log.Add;
        await player.StartAsync(Film, null, Ct);
        Assert.Equal("Couldn't start the built-in player", (await _log.WaitFor<PlaybackEvent.Failed>()).Message);
        Assert.True(player.State is { Failed: true, Tried: false }); // the file is not to blame
    }
}
