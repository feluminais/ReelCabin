using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Core.Tests.Players;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Playback;

public sealed class PlayerWatcherTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "reelcabin-test-" + Guid.NewGuid().ToString("N"));
    private readonly SettingsStore _settings;
    private readonly List<IAttachableSession> _offered = [];
    private readonly HashSet<IAttachableSession> _accepted = [];
    private string? _current;

    public PlayerWatcherTests()
    {
        Directory.CreateDirectory(_dir);
        _settings = new SettingsStore(Path.Combine(_dir, "settings.json"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, recursive: true);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private PlayerWatcher Watcher(params PlayerWatcher.Probe[] probes) => new(
        _settings,
        (session, _) =>
        {
            _offered.Add(session);
            return Task.FromResult(_accepted.Contains(session));
        },
        () => _current,
        probes);

    [Fact]
    public async Task Check_OffersTheFirstPlayerThatIsThere_AndStopsAtTheFirstThatAttaches()
    {
        var mpv = new FakeAttachableSession("mpv");
        var vlc = new FakeAttachableSession("VLC");
        _accepted.Add(mpv);
        _accepted.Add(vlc);
        await using var watcher = Watcher(_ => mpv, _ => vlc);

        await watcher.CheckAsync(Ct);

        Assert.Equal([mpv], _offered);
    }

    [Fact]
    public async Task Check_PlayerThatDoesNotAttach_LetsTheNextOneTry()
    {
        var mpv = new FakeAttachableSession("mpv");
        var vlc = new FakeAttachableSession("VLC");
        _accepted.Add(vlc);
        await using var watcher = Watcher(_ => mpv, _ => vlc);

        await watcher.CheckAsync(Ct);

        Assert.Equal([mpv, vlc], _offered);
    }

    [Fact]
    public async Task Check_ProbeWithNothingToTry_IsSkipped()
    {
        var vlc = new FakeAttachableSession("VLC");
        _accepted.Add(vlc);
        await using var watcher = Watcher(_ => null, _ => vlc);

        await watcher.CheckAsync(Ct);

        Assert.Equal([vlc], _offered);
    }

    [Fact]
    public async Task Check_APlayerIsFollowedAlready_OffersNothing()
    {
        _current = "mpv";
        var mpv = new FakeAttachableSession("mpv");
        await using var watcher = Watcher(_ => mpv);

        await watcher.CheckAsync(Ct);

        Assert.Empty(_offered);
    }

    [Fact]
    public async Task Check_SettingIsReadOnEveryLook()
    {
        var mpv = new FakeAttachableSession("mpv");
        await using var watcher = Watcher(_ => mpv);
        _settings.Save(new AppSettings { FollowOtherPlayers = false });
        await watcher.CheckAsync(Ct);

        _settings.Save(new AppSettings { FollowOtherPlayers = true });
        await watcher.CheckAsync(Ct);

        Assert.Single(_offered);
    }

    [Fact]
    public async Task Check_AttachThrows_LetsTheNextOneTry()
    {
        var vlc = new FakeAttachableSession("VLC");
        _accepted.Add(vlc);
        var calls = 0;
        await using var watcher = new PlayerWatcher(
            _settings,
            (session, _) => ++calls == 1 ? throw new InvalidOperationException("boom") : Task.FromResult(true),
            () => null,
            [_ => new FakeAttachableSession(), _ => vlc]);

        await watcher.CheckAsync(Ct);

        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Check_ProbesGetTheCurrentSettings()
    {
        _settings.Save(new AppSettings { VlcWebPort = 9090, VlcWebPassword = "secret" });
        AppSettings? seen = null;
        await using var watcher = Watcher(s =>
        {
            seen = s;
            return null;
        });

        await watcher.CheckAsync(Ct);

        Assert.Equal(9090, seen?.VlcWebPort);
        Assert.Equal("secret", seen?.VlcWebPassword);
    }

    [Fact]
    public async Task Started_LooksAgainAfterTheInterval_UntilDisposed()
    {
        var mpv = new FakeAttachableSession("mpv");
        var watcher = new PlayerWatcher(
            _settings,
            (session, _) =>
            {
                _offered.Add(session);
                return Task.FromResult(false);
            },
            () => null,
            [_ => mpv],
            TimeSpan.FromMilliseconds(20));

        watcher.Start();
        await Wait.UntilAsync(() => _offered.Count >= 3, Waiting.Timeout);
        await watcher.DisposeAsync();
        var seen = _offered.Count;
        // DisposeAsync waits for the looking loop, so this pause cannot fail a watcher that stops.
        // It catches one left running.
        await Task.Delay(100, Ct);

        Assert.Equal(seen, _offered.Count);
    }
    // One look that fails must not end the looking for the rest of the run, and must not pass unseen.
    [Fact]
    public async Task ALookThatFails_IsOneEntry_AndTheLookingGoesOn_UntilOneWorks()
    {
        var hub = new ActivityHub();
        var broken = true;
        var looks = 0;
        var watcher = new PlayerWatcher(
            _settings,
            (_, _) => Task.FromResult(false),
            () => null,
            [_ =>
            {
                Interlocked.Increment(ref looks);
                return Volatile.Read(ref broken) ? throw new InvalidOperationException("boom") : null;
            }],
            TimeSpan.FromMilliseconds(20),
            hub);

        watcher.Start();
        await Wait.UntilAsync(() => Volatile.Read(ref looks) >= 3, Waiting.Timeout);

        var entry = Assert.Single(hub.Recent);
        Assert.Equal((ActivityLevel.Warning, "Couldn't look for players you opened: boom"), (entry.Level, entry.Message));
        Assert.Equal(
            "Progress in a player you open yourself isn't saved until this works. The next try is in a few seconds.",
            entry.Hint);

        Volatile.Write(ref broken, false);
        await Wait.UntilAsync(() => hub.Recent.Count == 0, Waiting.Timeout);
        await watcher.DisposeAsync();
    }
}
