using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Party;
using ReelCabin.Core.Remote;
using ReelCabin.Server.Tests.ClientTests;

namespace ReelCabin.Server.Tests;

/// <summary>
/// Not part of a normal run. With REELCABIN_MEASURE=1 it seats two signed-in devices in one room of the real server, over
/// TLS on 127.0.0.1, each with a <see cref="PretendPlayer"/>, and measures how long it takes from a press at one of them
/// until the other's player is told. The times go to the test's output and to <c>reelcabin-party-delay.txt</c> in the temp
/// folder.
/// </summary>
[Trait("Category", "Measure")]
public sealed class PartyDelayMeasureTests
{
    private const string MeasureVariable = "REELCABIN_MEASURE";
    private const int Presses = 20;
    private static readonly TimeSpan Longest = TimeSpan.FromSeconds(20);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PressInAPlayer_ToTheOtherPlayerBeingTold(bool inside)
    {
        Assert.SkipUnless(
            Environment.GetEnvironmentVariable(MeasureVariable) == "1",
            $"Measuring is off: set {MeasureVariable}=1 to run it.");

        await using var live = await LiveServer.StartAsync(Ct);
        var (film, _) = await live.AddFilmAsync("Heat (1995).mkv", 1024);
        await using var host = await Seat.ConnectAsync(live, live.Phone, inside);
        await using var guest = await Seat.ConnectAsync(live, live.Fixture.Join(live.Fixture.NewPerson("Anna")), inside);
        Assert.Null(await host.Session.StartAsync(film, Ct));
        Assert.Null(await guest.Session.JoinAsync(host.Session.State!.Id, Ct));
        await host.Session.SendAsync(PartyCommandKind.Start);
        await guest.HeardAsync("player play");

        var times = new List<double>();
        var playing = true;
        for (var i = 0; i < Presses; i++)
        {
            // Longer than any echo window, which a player inside the app has none of, and never the same distance from a
            // tick twice.
            await Task.Delay(TimeSpan.FromMilliseconds((inside ? 700 : 2_500) + 37 * (i % 14)), Ct);
            guest.Forget();
            playing = !playing;
            var pressed = Stopwatch.GetTimestamp();
            if (inside)
                await host.Session.PressAsync(playing ? PartyCommandKind.Play : PartyCommandKind.Pause, null, Ct);
            else
                host.Playback.Player!.Press(playing);
            var told = await guest.HeardAsync(playing ? "player play" : "player pause");
            times.Add(Stopwatch.GetElapsedTime(pressed, told).TotalMilliseconds);
        }

        times.Sort();
        var report = new StringBuilder().AppendLine(string.Create(CultureInfo.InvariantCulture,
            $"Press to the other player being told, {Presses} presses in {(inside ? "a player inside the app" : "an external player")}: median {times[times.Count / 2]:0} ms, 95th percentile {times[times.Count * 95 / 100]:0} ms, longest {times[^1]:0} ms."));
        TestContext.Current.TestOutputHelper?.WriteLine(report.ToString());
        await File.AppendAllTextAsync(Path.Combine(Path.GetTempPath(), "reelcabin-party-delay.txt"), report.ToString(), Ct);
    }

    /// <summary>One signed-in device: its events connection, its session and its player.</summary>
    private sealed class Seat : IAsyncDisposable
    {
        private readonly Channel<(string What, long At)> _heard = Channel.CreateUnbounded<(string, long)>();
        private readonly CancellationTokenSource _stop = new();
        private readonly ApiClient _client;
        private readonly RemotePartyService _parties;
        private readonly Task _running;

        private Seat(LiveServer live, IssuedDevice device, bool inside)
        {
            ConnectionMonitor monitor = null!;
            _client = new ApiClient(
                new ServerEndpoint("Library", [$"127.0.0.1:{live.Port}"], live.Fingerprint), () => device.Token, happened => monitor.Report(happened));
            monitor = new ConnectionMonitor(_client);
            _parties = new RemotePartyService(_client, monitor);
            Playback = new PretendPlayback(what => _heard.Writer.TryWrite((what, Stopwatch.GetTimestamp())), inside);
            Session = new PartySession(_parties, Playback, TimeProvider.System);
            Connected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            monitor.Changed += () =>
            {
                if (monitor.State == ConnectionState.Connected) Connected.TrySetResult();
            };
            _running = monitor.RunAsync(_stop.Token);
        }

        public PretendPlayback Playback { get; }

        public PartySession Session { get; }

        private TaskCompletionSource Connected { get; }

        public static async Task<Seat> ConnectAsync(LiveServer live, IssuedDevice device, bool inside)
        {
            var seat = new Seat(live, device, inside);
            await seat.Connected.Task.WaitAsync(Longest, Ct);
            return seat;
        }

        public void Forget()
        {
            while (_heard.Reader.TryRead(out _))
            {
            }
        }

        public async Task<long> HeardAsync(string what)
        {
            using var late = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            late.CancelAfter(Longest);
            while (true)
            {
                var (heard, at) = await _heard.Reader.ReadAsync(late.Token);
                if (heard == what) return at;
            }
        }

        public async ValueTask DisposeAsync()
        {
            await Session.DisposeAsync();
            await _stop.CancelAsync();
            await _running;
            _parties.Dispose();
            _client.Dispose();
            _stop.Dispose();
        }
    }
}
