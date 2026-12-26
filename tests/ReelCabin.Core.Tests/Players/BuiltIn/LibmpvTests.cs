using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Runtime.InteropServices;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Tests.Support;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Players.BuiltIn;

/// <summary>
/// The built-in player on the real libmpv, with the processor alone and no sound device, so they run anywhere. Skipped until
/// scripts/Get-Libmpv.ps1 has fetched the DLL. The film is 40 s of 320x180 at 12 frames a second with a full picture every 4 s,
/// two sound tracks (eng, ukr), two subtitles (eng as text, ukr styled) and three chapters.
/// </summary>
public sealed class LibmpvTests : IDisposable
{
    private const double FrameS = 1.0 / 12;

    private static readonly string Library = Path.GetFullPath(
        Path.Combine(SourceTree.ProjectDirectory, "..", "..", "artifacts", "libmpv", "libmpv-2.dll"));

    private static readonly string Film = Path.Combine(AppContext.BaseDirectory, "Fixtures", "Media", "player.mkv");

    private readonly PlaybackLog _log = new();
    private readonly string _folder = Directory.CreateTempSubdirectory("reelcabin-libmpv").FullName;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public LibmpvTests()
    {
        Assert.SkipUnless(File.Exists(Library), "scripts/Get-Libmpv.ps1 hasn't fetched libmpv.");
        Assert.SkipUnless(Libmpv.Load(Library, out var problem), $"libmpv can't be loaded here: {problem}");
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static IMpv Connect(IReadOnlyDictionary<string, string> options, IMpvListener listener) =>
        new MpvCore(new Dictionary<string, string>(options, StringComparer.Ordinal) { ["hwdec"] = "no", ["ao"] = "null" }, listener, "Test player");

    private BuiltInPlayer Player(PlaybackTracks? tracks = null, Action<BuiltInPlayer>? pictureWanted = null, params SubtitleFile[] subtitles)
    {
        var player = new BuiltInPlayer(tracks ?? new PlaybackTracks(), new PlayerTuning(), Connect, pictureWanted,
            (_, _) => Task.FromResult<IReadOnlyList<SubtitleFile>>(subtitles));
        player.Event += _log.Add;
        return player;
    }

    private async Task<BuiltInPlayer> OpenAsync(BuiltInPlayer player, double startS = 0, bool paused = true, string? file = null)
    {
        await player.StartAsync(file ?? Film, TimeSpan.FromSeconds(startS), paused, Ct);
        await _log.WaitFor<PlaybackEvent.Loaded>();
        return player;
    }

    private static int? Shown(BuiltInPlayer player, TrackKind kind) => player.State.Tracks.FirstOrDefault(t => t.Kind == kind && t.Selected)?.Id;

    [Fact]
    public async Task Opens_a_film_with_its_tracks_and_chapters()
    {
        await using var player = await OpenAsync(Player(new PlaybackTracks("uk", "uk")), startS: 12);
        await Wait.UntilAsync(() => player.State.Tracks.Count == 5);

        var state = player.State;
        Assert.True(state.Open);
        Assert.Equal(40, state.Duration.TotalSeconds, 0.1);
        Assert.Equal(["eng", "ukr"], state.Tracks.Where(t => t.Kind == TrackKind.Audio).Select(t => t.Language));
        Assert.Equal([2, 1], state.Tracks.Where(t => t.Kind == TrackKind.Audio).Select(t => t.Channels));
        Assert.Equal([new PlayerChapter("Opening", 0), new PlayerChapter(null, 15), new PlayerChapter("Ending", 30)], state.Chapters);
        Assert.Equal((2, 2), (Shown(player, TrackKind.Audio), Shown(player, TrackKind.Subtitle)));
        Assert.Equal(12, player.Position.TotalSeconds, 0.1);
    }

    [Fact]
    public async Task Plays_seeks_and_steps()
    {
        await using var player = await OpenAsync(Shown(out _), paused: false);
        await Wait.UntilAsync(() => player.Position.TotalSeconds > 0.3);

        player.Pause();
        player.Seek(TimeSpan.FromSeconds(21.5));
        await _log.WaitFor<PlaybackEvent.Paused>();
        Assert.Equal(21.5, player.Position.TotalSeconds, FrameS);

        // Once the seek is done, one frame on is one frame on.
        await Task.Delay(300, Ct);
        var before = player.Position.TotalSeconds;
        player.Step(forward: true);
        await Wait.UntilAsync(() => player.Position.TotalSeconds > before);
        Assert.Equal(before + FrameS, player.Position.TotalSeconds, 0.01);
        player.Step(forward: false);
        await Wait.UntilAsync(() => player.Position.TotalSeconds < before + FrameS / 2);
        Assert.Equal(before, player.Position.TotalSeconds, 0.01);
        Assert.Single(_log.OfType<PlaybackEvent.Playing>());

        player.Play();
        await Wait.UntilAsync(() => player.Position.TotalSeconds > before + 0.3);
        Assert.Equal(2, _log.OfType<PlaybackEvent.Playing>().Count);
    }

    [Fact]
    public async Task Reaches_the_end_once_and_starts_over()
    {
        await using var player = await OpenAsync(Player(), startS: 39.2, paused: false);
        await _log.WaitFor<PlaybackEvent.Ended>();
        Assert.True(player.State.Ended);
        Assert.False(player.State.Playing);

        player.Play();
        await Wait.UntilAsync(() => player.State is { Ended: false, Playing: true } && player.Position.TotalSeconds is > 0.2 and < 5);
        Assert.Single(_log.OfType<PlaybackEvent.Ended>());
    }

    [Fact]
    public async Task Changing_the_sound_and_subtitles_does_not_stop_the_film()
    {
        await using var player = await OpenAsync(Player(), paused: false);
        player.Tune(player.Tuning with { ReduceLoudSounds = true, Volume = 180, Speed = 1.5, AudioDelayS = 0.2 });
        player.PickAudio(2);
        player.PickSubtitle(2);
        await Wait.UntilAsync(() => (Shown(player, TrackKind.Audio), Shown(player, TrackKind.Subtitle)) == (2, 2));
        player.PickSubtitle(null);
        player.Tune(player.Tuning with { ReduceLoudSounds = false });
        await Wait.UntilAsync(() => Shown(player, TrackKind.Subtitle) is null);
        var at = player.Position;
        await Wait.UntilAsync(() => player.Position > at + TimeSpan.FromSeconds(0.5));
        Assert.False(player.State.Failed);
    }

    [Fact]
    public async Task Says_how_the_film_plays()
    {
        await using var player = await OpenAsync(Shown(out var screen), startS: 5, paused: false);
        await Wait.UntilAsync(() => player.Position.TotalSeconds > 5.5);
        var stats = await player.StatsAsync();
        Assert.Equal(
            ("h264", 320, 180, 12.0, "opus", 2),
            (stats.VideoCodec, stats.Width, stats.Height, stats.FramesPerSecond, stats.AudioCodec, stats.AudioChannels));
        Assert.Null(stats.HardwareDecoder);
        Assert.False(stats.Hdr);
        Assert.Equal(320 / 180.0, player.State.Shape!.Value, 0.01);
        Assert.NotEmpty(screen.Last);
    }

    // From a slow drive the lines come after libmpv has drawn, and a seek in the meantime must not end up somewhere else.
    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    public async Task Subtitles_picked_on_pause_are_drawn(int slowMs)
    {
        using var server = new FileServer(Film);
        var screen = new Screen();
        var player = new BuiltInPlayer(new PlaybackTracks(Subtitles: PlaybackTracks.Off), new PlayerTuning(), ConnectAsToDrive, screen.Attach);
        player.Event += _log.Add;
        await using var opened = await OpenAsync(player, startS: 6, file: slowMs == 0 ? Film : server.Url("film.mkv"));
        await screen.SettleAsync();
        var bare = screen.Last;
        server.DelayMs = slowMs;
        for (var i = 0; i < 6; i++)
        {
            player.PickSubtitle((i % 2) + 1);
            await Wait.UntilAsync(() => Rows(bare, screen.Last).Count > 0, because: $"pick {i}");
            await screen.SettleAsync();
            Assert.Equal(6, player.Position.TotalSeconds, FrameS);
            player.PickSubtitle(null);
            await Wait.UntilAsync(() => Rows(bare, screen.Last).Count == 0, because: $"off {i}");
        }

        // libmpv keeps more of a stream than of a file on a drive, and handles seeks differently for it.
        static IMpv ConnectAsToDrive(IReadOnlyDictionary<string, string> options, IMpvListener listener) =>
            Connect(new Dictionary<string, string>(options, StringComparer.Ordinal) { ["cache"] = "no" }, listener);
    }

    // Styled subtitles too: a larger margin would move plain text alone.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Subtitles_go_above_what_covers_the_bottom(int track)
    {
        await using var player = await OpenAsync(Shown(out var screen, new PlaybackTracks(Subtitles: PlaybackTracks.Off)), startS: 6);
        await screen.SettleAsync();
        var bare = screen.Last;

        player.PickSubtitle(track);
        await Wait.UntilAsync(() => Rows(bare, screen.Last).Count > 0);
        await screen.SettleAsync();
        var low = Rows(bare, screen.Last);
        Assert.InRange(low.Max(), Screen.Height * 0.8, Screen.Height);

        player.CoverBottom(0.3);
        await Wait.UntilAsync(() => Rows(bare, screen.Last) is { Count: > 0 } rows && rows.Max() < Screen.Height * 0.75);
        player.CoverBottom(0);
        await Wait.UntilAsync(() => Rows(bare, screen.Last).SequenceEqual(low));
    }

    [Fact]
    public async Task Opens_a_stream_again_with_the_same_tracks_and_its_subtitle_files()
    {
        using var server = new FileServer(Film);
        var subtitle = Path.Combine(_folder, "film.uk.srt");
        await File.WriteAllTextAsync(subtitle, "1\n00:00:01,000 --> 00:00:39,000\nПривіт\n", Ct);
        server.Add("film.uk.srt", subtitle);

        // The film has none in the language wished for, so the file that is is the one to pick.
        await using var player = await OpenAsync(
            Player(
                new PlaybackTracks(Subtitles: "pl"),
                subtitles: [new SubtitleFile("http://127.0.0.1:1/gone.srt", null, "de"), new SubtitleFile(server.Url("film.uk.srt"), "signs", "pl")]),
            file: server.Url("film.mkv"));
        await Wait.UntilAsync(() => player.State.Tracks.Any(t => t is { External: true, Selected: true, Language: "pl", Title: "signs" }));
        var shown = Shown(player, TrackKind.Subtitle);
        player.PickAudio(2);
        player.Seek(TimeSpan.FromSeconds(25));
        await Wait.UntilAsync(() => Shown(player, TrackKind.Audio) == 2);
        await Task.Delay(300, Ct);

        player.Reopen();
        await Wait.UntilAsync(() => player.State.Open && Shown(player, TrackKind.Audio) == 2 && Shown(player, TrackKind.Subtitle) == shown);
        Assert.Equal(25, player.Position.TotalSeconds, FrameS);
        Assert.Single(_log.OfType<PlaybackEvent.Loaded>());
        Assert.False(player.State.Playing);
    }

    [Fact]
    public async Task What_is_not_a_film_fails()
    {
        var text = Path.Combine(_folder, "notes.mkv");
        await File.WriteAllTextAsync(text, "Not a film.", Ct);
        await using var player = Player();
        await player.StartAsync(text, null, Ct);
        Assert.Equal("This file can't be played", (await _log.WaitFor<PlaybackEvent.Failed>()).Message);
        Assert.Empty(_log.OfType<PlaybackEvent.Loaded>());
    }

    // A server calls something a film that is a list of other files. Without access-references=no libmpv opens them.
    [Fact]
    public async Task A_stream_can_not_make_the_player_open_other_files()
    {
        var list = Path.Combine(_folder, "list.mkv");
        await File.WriteAllTextAsync(list, $"#EXTM3U\n#EXTINF:40,Film\n{Film}\n", Ct);
        using var server = new FileServer(list);
        await using var player = Player();
        await player.StartAsync(server.Url("film.mkv"), null, Ct);
        await _log.WaitFor<PlaybackEvent.Failed>();
        Assert.Empty(_log.OfType<PlaybackEvent.Loaded>());
    }

    // The same with a subtitle. A playlist has to open other files, and is known by its name.
    [Theory]
    [InlineData("film.mkv")]
    [InlineData("index.m3u8")]
    public async Task A_subtitle_of_a_stream_can_not_make_the_player_open_other_files(string film)
    {
        using var elsewhere = new FileServer(Film);
        var list = Path.Combine(_folder, "list.srt");
        await File.WriteAllTextAsync(list, $"# mpv EDL v0\n{elsewhere.Url("film.mkv")}\n", Ct);
        using var server = new FileServer(Film);
        server.Add("index.m3u8", Film);
        server.Add("list.srt", list);

        await using var player = await OpenAsync(Player(subtitles: [new SubtitleFile(server.Url("list.srt"), null, "en")]), file: server.Url(film));
        await Wait.UntilAsync(() => server.Asked.Contains("list.srt"));
        await Task.Delay(500, Ct);
        Assert.Empty(elsewhere.Asked);
    }

    [Fact]
    public async Task Closing_and_switching_while_a_film_opens_leaves_nothing_behind()
    {
        // The first few settle what the process keeps for good: the DLL, its codecs and fonts, and the pool's own threads.
        for (var i = 0; i < 5; i++) await OpenBrieflyAsync(i);
        var (threads, handles) = Held();
        for (var i = 0; i < 50; i++) await OpenBrieflyAsync(i);

        // Some of it is given back a moment later.
        await Wait.UntilAsync(() => Held() is var held && held.Threads <= threads + 4 && held.Handles <= handles + 40,
            because: $"started with {threads} threads and {handles} handles, now {Held()}");

        async Task OpenBrieflyAsync(int i)
        {
            var player = new BuiltInPlayer(new PlaybackTracks(), new PlayerTuning(), Connect, new Screen().Attach);
            await player.StartAsync(Film, TimeSpan.FromSeconds(i % 30), paused: false, Ct);
            await Task.Delay(i % 5 * 15, Ct);
            await player.DisposeAsync();
            if (i % 5 != 0) return;

            await using var previews = new PreviewFrames(Film, Connect);
            var drawn = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            previews.Ready += drawn.SetResult;
            previews.At(TimeSpan.FromSeconds(i % 30));
            await drawn.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
        }

        static (int Threads, int Handles) Held()
        {
            // An ended thread keeps its handle until its object is collected.
            GC.Collect();
            GC.WaitForPendingFinalizers();
            using var process = Process.GetCurrentProcess();
            return (process.Threads.Count, process.HandleCount);
        }
    }

    [Fact]
    public async Task Previews_come_from_any_place_without_the_player()
    {
        await using var previews = new PreviewFrames(Film, Connect);
        var ready = 0;
        previews.Ready += () => Interlocked.Increment(ref ready);
        Assert.Null(previews.At(TimeSpan.FromSeconds(31)));
        await Wait.UntilAsync(() => Volatile.Read(ref ready) == 1);
        var late = previews.At(TimeSpan.FromSeconds(31))!;
        Assert.Equal((320, 180), (late.Width, late.Height));
        Assert.Same(late, previews.At(TimeSpan.FromSeconds(28)));

        Assert.Null(previews.At(TimeSpan.FromSeconds(1)));
        await Wait.UntilAsync(() => previews.At(TimeSpan.FromSeconds(1)) is not null);
        Assert.NotEmpty(Rows(late.Pixels, previews.At(TimeSpan.FromSeconds(1))!.Pixels));
    }

    [Fact]
    public async Task A_preview_that_failed_is_drawn_when_it_is_asked_for_again_later()
    {
        // As a drive that is slow to answer: the film can't be read at first.
        var late = Path.Combine(_folder, "late.mkv");
        await using var previews = new PreviewFrames(late, Connect) { AsksAgainAfter = TimeSpan.FromSeconds(1) };
        Assert.Null(previews.At(TimeSpan.FromSeconds(11)));
        await Task.Delay(500, Ct);
        File.Copy(Film, late);
        Assert.Null(previews.At(TimeSpan.FromSeconds(11)));

        await Wait.UntilAsync(() => previews.At(TimeSpan.FromSeconds(11)) is not null);
    }

    [Fact]
    public async Task A_file_without_pictures_has_no_previews()
    {
        var text = Path.Combine(_folder, "notes.mkv");
        await File.WriteAllTextAsync(text, "Not a film.", Ct);
        var previews = new PreviewFrames(text, Connect);
        previews.Ready += () => Assert.Fail("There is no picture.");
        Assert.Null(previews.At(TimeSpan.Zero));
        await Task.Delay(500, Ct);
        await previews.DisposeAsync();
        Assert.Null(previews.At(TimeSpan.Zero));
    }

    private BuiltInPlayer Shown(out Screen screen, PlaybackTracks? tracks = null)
    {
        var shown = new Screen();
        screen = shown;
        return Player(tracks, shown.Attach);
    }

    // The rows of the picture that differ between two frames.
    private static List<int> Rows(byte[] one, byte[] other)
    {
        var rows = new List<int>();
        if (one.Length != other.Length) return rows;
        for (var row = 0; row < Screen.Height; row++)
        {
            for (var at = row * Screen.Stride; at < (row + 1) * Screen.Stride; at += 4)
            {
                if (Math.Abs(one[at] - other[at]) + Math.Abs(one[at + 1] - other[at + 1]) + Math.Abs(one[at + 2] - other[at + 2]) < 60) continue;
                rows.Add(row);
                break;
            }
        }

        return rows;
    }

    /// <summary>Shows a player's picture in memory, on its own thread, as the app's video surface does on a graphics card.</summary>
    private sealed class Screen
    {
        public const int Width = 320;
        public const int Height = 180;
        public const int Stride = Width * 4;

        private readonly AutoResetEvent _wake = new(false);
        private readonly TaskCompletionSource _ended = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool _stop;
        private volatile byte[] _last = [];
        private long _drawnAt;

        public byte[] Last => _last;

        public void Attach(BuiltInPlayer player)
        {
            var picture = player.OpenPicture(0, () => _wake.Set(), () =>
            {
                _stop = true;
                _wake.Set();
                return _ended.Task;
            });
            if (picture is null) return;
            new Thread(() => Draw(picture)) { IsBackground = true, Name = "Test screen" }.Start();
        }

        /// <summary>Waits until nothing new was drawn for a moment, as with a paused film.</summary>
        public Task SettleAsync() => Wait.UntilAsync(() => _last.Length > 0 && Stopwatch.GetElapsedTime(Volatile.Read(ref _drawnAt)).TotalMilliseconds > 300);

        private void Draw(MpvPicture picture)
        {
            while (!_stop)
            {
                _wake.WaitOne();
                if (_stop || !picture.Update()) continue;
                var pixels = new byte[Stride * Height];
                var pinned = GCHandle.Alloc(pixels, GCHandleType.Pinned);
                var drawn = picture.RenderTo(pinned.AddrOfPinnedObject(), Width, Height, Stride, onTime: true);
                pinned.Free();
                picture.Presented();
                if (!drawn) continue;
                _last = pixels;
                Volatile.Write(ref _drawnAt, Stopwatch.GetTimestamp());
            }

            picture.Dispose();
            _ended.SetResult();
        }
    }

    /// <summary>Serves files over loopback HTTP with ranges, as the app's stream proxy does.</summary>
    private sealed class FileServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly ConcurrentDictionary<string, string> _files = new(StringComparer.Ordinal);
        private readonly string _origin;

        public FileServer(string film)
        {
            var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            _origin = $"http://127.0.0.1:{((IPEndPoint)probe.LocalEndpoint).Port}/";
            probe.Stop();
            _listener.Prefixes.Add(_origin);
            _listener.Start();
            Add("film.mkv", film);
            _ = Task.Run(ServeAsync);
        }

        /// <summary>The names asked for, in order.</summary>
        public ConcurrentQueue<string> Asked { get; } = [];

        /// <summary>How long each request waits for its answer.</summary>
        public volatile int DelayMs;

        public void Add(string name, string path) => _files[name] = path;

        public string Url(string name) => _origin + name;

        public void Dispose() => _listener.Close();

        private async Task ServeAsync()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }

                _ = Task.Run(() => Answer(context));
            }
        }

        private void Answer(HttpListenerContext context)
        {
            try
            {
                using var response = context.Response;
                var name = context.Request.Url!.AbsolutePath.TrimStart('/');
                Asked.Enqueue(name);
                if (!_files.TryGetValue(name, out var path))
                {
                    response.StatusCode = 404;
                    return;
                }

                Thread.Sleep(DelayMs);
                var bytes = File.ReadAllBytes(path);
                var from = 0;
                if (context.Request.Headers["Range"] is { } range)
                {
                    from = int.Parse(range["bytes=".Length..].Split('-')[0], System.Globalization.CultureInfo.InvariantCulture);
                    response.StatusCode = 206;
                    response.Headers["Content-Range"] = $"bytes {from}-{bytes.Length - 1}/{bytes.Length}";
                }

                response.Headers["Accept-Ranges"] = "bytes";
                response.ContentType = "application/octet-stream";
                response.ContentLength64 = bytes.Length - from;
                response.OutputStream.Write(bytes, from, bytes.Length - from);
            }
            catch (Exception e) when (e is HttpListenerException or InvalidOperationException or IOException)
            {
                // The player let go of the request.
            }
        }
    }
}
