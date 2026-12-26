using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Players.BuiltIn;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Storage;
using ReelCabin.Tests;

namespace ReelCabin.Core.Tests.Players.BuiltIn;

/// <summary>The built-in player behind <see cref="PlaybackService"/>, as the app runs it, with libmpv played by a <see cref="FakeMpv"/>.</summary>
public sealed class BuiltInPlaybackTests : IAsyncDisposable
{
    private const string Film = @"D:\Films\Film (2024).mkv";
    private const double Hour = 3600;

    private readonly string _dir = Directory.CreateTempSubdirectory("reelcabin-built-in-").FullName;
    private readonly ActivityHub _hub = new();
    private readonly Library _library = new();
    private readonly List<(BuiltInPlayer Player, FakeMpv Mpv)> _opened = [];
    private readonly PlaybackService _service;

    public BuiltInPlaybackTests()
    {
        var detector = new PlayerDetector(_ => false, () => [], _hub, builtIn: () => true);
        _service = new PlaybackService(_library, _library, detector, new SettingsStore(Path.Combine(_dir, "settings.json")), _hub, (_, tracks) =>
        {
            var mpv = new FakeMpv();
            var player = new BuiltInPlayer(tracks, new PlayerTuning(), mpv.Connect);
            _opened.Add((player, mpv));
            return player;
        });
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask DisposeAsync()
    {
        await _service.DisposeAsync();
        Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public async Task Resumes_and_saves_where_it_was_closed()
    {
        _library.SavedS = 600;
        var (player, mpv) = await PlayAsync();
        Assert.Contains("start=600.000,", mpv.Sent[^1], StringComparison.Ordinal);
        await Wait.UntilAsync(() => _service.IsPlaying);

        mpv.Listener.Number(MpvProperty.TimePos, 700.4);
        player.Close();

        await Wait.UntilAsync(() => mpv.Disposed);
        Assert.Equal(700.4, _library.Saves[^1]);
        Assert.False(_service.IsPlaying);
        Assert.Null(_hub.Current.PlayerName);
    }

    [Fact]
    public async Task Counts_as_watched_at_nine_tenths()
    {
        var (_, mpv) = await PlayAsync();
        mpv.Listener.Number(MpvProperty.TimePos, Hour * 0.91);
        await Wait.UntilAsync(() => _library.Watched);
    }

    [Fact]
    public async Task A_player_closed_while_its_film_opens_keeps_the_saved_place_and_asks_nothing()
    {
        _library.SavedS = 600;
        var asked = false;
        _service.AskFinished += (_, _) => asked = true;
        await _service.PlayAsync(1, fromStart: false, Ct);
        _opened[0].Player.Close();

        await Wait.UntilAsync(() => _opened[0].Mpv.Disposed || _service.CurrentPlayer is null);
        Assert.Empty(_library.Saves);
        Assert.False(asked);
        Assert.Empty(_hub.Recent);
    }

    [Fact]
    public async Task The_next_film_ends_the_one_before()
    {
        var (first, mpv) = await PlayAsync();
        var closed = 0;
        first.Closed += () => closed++;
        mpv.Listener.Number(MpvProperty.TimePos, 120);

        await PlayAsync();

        Assert.True(mpv.Disposed);
        Assert.Equal(1, closed);
        Assert.Contains(120, _library.Saves);
        Assert.Equal("Built-in player", _hub.Current.PlayerName);
    }

    private async Task<(BuiltInPlayer Player, FakeMpv Mpv)> PlayAsync()
    {
        await _service.PlayAsync(1, fromStart: false, Ct);
        var (player, mpv) = _opened[^1];
        await Wait.UntilAsync(() => mpv.Sent.Exists(sent => sent.StartsWith("loadfile", StringComparison.Ordinal)));
        mpv.Load(Hour);
        await Wait.UntilAsync(() => player.Now is not null);
        return (player, mpv);
    }

    private sealed class Library : IPlaybackSource, IProgressSink
    {
        private readonly Lock _gate = new();
        private readonly List<double> _saves = [];
        private bool _watched;

        public double? SavedS { get; set; }

        public IReadOnlyList<double> Saves
        {
            get { lock (_gate) return [.. _saves]; }
        }

        public bool Watched
        {
            get { lock (_gate) return _watched; }
        }

        public Task<PlayTarget?> ResolveAsync(int fileId, CancellationToken ct) => Task.FromResult<PlayTarget?>(new PlayTarget(
            fileId, Film, "Film", Hour, SavedS is { } at ? new Progress(fileId, at, Hour, Watched: false, default) : null, Missing: false));

        public PlayTarget? FindByLocator(string locator) => null;

        public void Save(int fileId, double positionS, double durationS)
        {
            lock (_gate) _saves.Add(positionS);
        }

        public void SetWatched(int fileId, bool watched)
        {
            lock (_gate) _watched = watched;
        }
    }
}
