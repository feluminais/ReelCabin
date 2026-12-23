using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Tests.Support;

namespace ReelCabin.Core.Tests.Metadata;

public sealed class ConnectivityTests
{
    private readonly FakeClock _clock = new();
    private readonly ActivityHub _hub = new();

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReportOffline_ProbesEveryMinute_UntilTheProbeSucceeds()
    {
        var answers = new Queue<bool>([false, false, true]);
        // The instant clock lets the retry loop run to the end on its own thread. Hold its first probe until the
        // offline state has been checked.
        var checkedOffline = new TaskCompletionSource();
        using var connectivity = new Connectivity(
            async ct =>
            {
                await checkedOffline.Task.WaitAsync(ct);
                return answers.Dequeue();
            },
            _clock,
            _hub);
        var changes = new List<bool>();
        var restored = new TaskCompletionSource();
        connectivity.Changed += online =>
        {
            changes.Add(online);
            if (online) restored.TrySetResult();
        };

        connectivity.ReportOffline();
        Assert.False(connectivity.IsOnline);
        Assert.False(_hub.Current.Online);
        checkedOffline.SetResult();
        await restored.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.True(connectivity.IsOnline);
        Assert.True(_hub.Current.Online);
        Assert.Equal([false, true], changes);
        Assert.Equal([TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60), TimeSpan.FromSeconds(60)], _clock.Delays);
    }

    [Fact]
    public async Task ProbeThatThrows_CountsAsOffline()
    {
        var calls = 0;
        var restored = new TaskCompletionSource();
        using var connectivity = new Connectivity(
            _ => ++calls == 1 ? throw new HttpRequestException("no route") : Task.FromResult(true), _clock, _hub);
        connectivity.Changed += online =>
        {
            if (online) restored.TrySetResult();
        };

        connectivity.ReportOffline();
        await restored.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);

        Assert.Equal(2, calls);
    }

    [Fact]
    public void ReportOffline_WhileAlreadyOffline_RaisesNoSecondEvent()
    {
        var gate = new TaskCompletionSource<bool>();
        using var connectivity = new Connectivity(ct => gate.Task.WaitAsync(ct), _clock, _hub);
        var changes = 0;
        connectivity.Changed += _ => changes++;

        connectivity.ReportOffline();
        connectivity.ReportOffline();

        Assert.Equal(1, changes);
    }

    [Theory]
    [InlineData(ApiService.Tmdb, "api.themoviedb.org")]
    [InlineData(ApiService.Omdb, "www.omdbapi.com")]
    [InlineData(ApiService.Wikimedia, "www.wikidata.org")]
    public async Task TheProbe_AsksTheServiceInUse(ApiService inUse, string host)
    {
        var asked = new List<string>();
        using var http = new HttpClient(new StubHandler((_, request) =>
        {
            asked.Add(request.RequestUri!.Host);
            Assert.Equal(inUse == ApiService.Wikimedia, request.Headers.UserAgent.Count > 0); // Wikimedia asks for the app's name
            return new HttpResponseMessage(System.Net.HttpStatusCode.Unauthorized); // any answer means reachable
        }));

        Assert.True(await Connectivity.ProbeFor(http, () => inUse)(Ct));

        Assert.Equal([host], asked);
    }

    [Fact]
    public async Task CheckSoon_ProbesInTheBackground_AndGoesOfflineOnlyWhenTheProbeFails()
    {
        var up = true;
        var probes = 0;
        using var connectivity = new Connectivity(
            _ =>
            {
                Interlocked.Increment(ref probes);
                return Task.FromResult(up);
            },
            new FakeClock(),
            _hub);
        var offline = new TaskCompletionSource();
        connectivity.Changed += online =>
        {
            if (!online) offline.TrySetResult();
        };

        connectivity.CheckSoon();
        await Wait.UntilAsync(() => Volatile.Read(ref probes) >= 1, TimeSpan.FromSeconds(5));
        Assert.True(connectivity.IsOnline);

        up = false;
        await Wait.UntilAsync(() =>
        {
            connectivity.CheckSoon();
            return !connectivity.IsOnline;
        }, TimeSpan.FromSeconds(5));
        await offline.Task.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }
}
