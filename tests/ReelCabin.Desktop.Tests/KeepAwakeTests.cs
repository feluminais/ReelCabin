using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Players;
using ReelCabin.Core.Settings;
using ReelCabin.Desktop.Tests.Support;
using ReelCabin.Server;
using Microsoft.Extensions.DependencyInjection;

namespace ReelCabin.Desktop.Tests;

/// <summary>When the PC is held awake, on the app's real composition with a stand-in for Windows.</summary>
public sealed class KeepAwakeTests : IAsyncDisposable
{
    private readonly SharingWorld _world = new();

    public KeepAwakeTests() => _world.OpenDatabase();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private KeepAwake Awake => _world.Services.GetRequiredService<KeepAwake>();

    private PlaybackService Playback => _world.Services.GetRequiredService<PlaybackService>();

    private bool Held => _world.Sleep.Held;

    public ValueTask DisposeAsync() => _world.DisposeAsync();

    private void Choose(KeepAwakeSettings cases) => _world.Settings.Update(s => s with { KeepAwake = cases });

    private void Start() => Awake.Start(Playback, _world.Sharing);

    private StreamLease OpenStream()
    {
        var account = new Account(2, "Anna", AccountRole.Viewer, false, true, null, DateTime.UnixEpoch, null);
        var device = new Device(10, 2, "Laptop", DateTime.UnixEpoch, null, null);
        return _world.Streams.Open(
            new RequestViewer(new Viewer(2, null), account, device),
            new ReachableFile(1, 7, @"C:\library\1.mkv", "1.mkv", "Heat", null, 100, false), CancellationToken.None, out _);
    }

    [Fact]
    public async Task ByDefault_OnlyAStreamHoldsIt()
    {
        Start();
        await _world.Sharing.SetOnAsync(true);
        var player = new FollowedPlayer();
        await Playback.AttachAsync(player, Ct);
        player.Raise(new PlaybackEvent.Playing());
        Assert.False(Held);

        var stream = OpenStream();
        Assert.True(Held);
        _world.Streams.Close(stream.Session);
        Assert.False(Held);
    }

    [Fact]
    public async Task Sharing_HoldsIt_WhileOn()
    {
        Choose(new KeepAwakeSettings { Streaming = false, Sharing = true });
        Start();
        Assert.False(Held);

        await _world.Sharing.SetOnAsync(true);
        Assert.True(Held);
        OpenStream();
        await _world.Sharing.SetOnAsync(false);
        Assert.False(Held);
    }

    [Fact]
    public async Task Playback_HoldsIt_InAPlayerOpenedOutsideTheApp_UntilPausedOrClosed()
    {
        Choose(new KeepAwakeSettings { Playback = true });
        Start();
        var player = new FollowedPlayer();
        await Playback.AttachAsync(player, Ct);
        Assert.False(Held);

        player.Raise(new PlaybackEvent.Playing());
        Assert.True(Held);
        player.Raise(new PlaybackEvent.Paused());
        Assert.False(Held);
        player.Raise(new PlaybackEvent.Playing());
        Assert.True(Held);
        player.Raise(new PlaybackEvent.Closed());
        Assert.False(Held);
    }

    [Fact]
    public void AppOpen_HoldsIt_FromTheStartToTheStop()
    {
        Choose(new KeepAwakeSettings { AppOpen = true });
        _ = Awake;
        Assert.False(Held);

        Start();
        Assert.True(Held);
        Awake.Stop();
        Assert.False(Held);

        OpenStream(); // one that comes in while the app is closing
        Assert.False(Held);
    }

    [Fact]
    public void OneCaseEnding_KeepsItHeld_WhileAnotherApplies()
    {
        Choose(new KeepAwakeSettings { AppOpen = true });
        Start();

        var stream = OpenStream();
        _world.Streams.Close(stream.Session);

        Assert.True(Held);
    }

    [Fact]
    public void AChoice_AppliesAtOnce()
    {
        Start();
        OpenStream();
        Assert.True(Held);

        Choose(new KeepAwakeSettings { Streaming = false });
        Assert.False(Held);
        Choose(new KeepAwakeSettings { Streaming = true });
        Assert.True(Held);
        Choose(new KeepAwakeSettings { Streaming = false, AppOpen = true });
        Assert.True(Held);
    }

    [Fact]
    public async Task TheApp_HoldsItFromItsStart_AndLetsGoOnQuit()
    {
        Choose(new KeepAwakeSettings { AppOpen = true });
        var host = _world.Services.GetRequiredService<AppHost>();

        host.Start();
        Assert.True(Held);
        await host.Startup.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await host.StopAsync();

        Assert.False(Held);
    }

    private sealed class FollowedPlayer : IAttachableSession
    {
        public event Action<PlaybackEvent>? Event;

        public string PlayerName => "mpv";

        public bool TracksProgress => true;

        public void Raise(PlaybackEvent e) => Event?.Invoke(e);

        public Task<bool> AttachAsync(CancellationToken ct)
        {
            Raise(new PlaybackEvent.FileChanged(@"D:\Elsewhere\Other.mkv"));
            return Task.FromResult(true);
        }

        public Task StartAsync(string filePath, TimeSpan? startAt, CancellationToken ct) => throw new NotSupportedException();

        public Task<TimeSpan?> GetPositionAsync(CancellationToken ct) => Task.FromResult<TimeSpan?>(null);

        public void Detach()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
