using System.Net.NetworkInformation;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata.Wikidata;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Whether the metadata service in use can be reached: TMDB, or without its key OMDb, or without either Wikidata. It starts out online and
/// goes offline when <see cref="ReportOffline"/> is called, a probe gets no answer or the network drops. While offline
/// it probes every minute, and whenever Windows reports a network again, until the probe gets an answer.
/// </summary>
public sealed class Connectivity : IDisposable
{
    public static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(60);
    public static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(10);
    public static readonly Uri ProbeUri = new("https://api.themoviedb.org/3/configuration");
    public static readonly Uri OmdbProbeUri = new("https://www.omdbapi.com/");
    public static readonly Uri WikidataProbeUri = new("https://www.wikidata.org/w/api.php");

    private readonly Func<CancellationToken, Task<bool>> _probe;
    private readonly TimeProvider _time;
    private readonly ActivityHub _hub;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly object _gate = new();
    private bool _online = true;
    private bool _retrying;
    private bool _subscribed;
    private bool _disposed;
    private int _checking;

    public Connectivity(Func<CancellationToken, Task<bool>> probe, TimeProvider time, ActivityHub hub)
    {
        _probe = probe;
        _time = time;
        _hub = hub;
    }

    /// <summary>Raised from a background thread when the state flips. Not raised for a repeat of the same state.</summary>
    public event Action<bool>? Changed;

    public bool IsOnline
    {
        get { lock (_gate) return _online; }
    }

    /// <summary>
    /// The usual probe: a HEAD request, with no key, to the service <paramref name="inUse"/> names when the probe runs.
    /// Any answer, even a 401, means the host is reachable. Only a failed or timed-out request means offline.
    /// </summary>
    public static Func<CancellationToken, Task<bool>> ProbeFor(HttpClient http, Func<ApiService> inUse) => async ct =>
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeout);
        try
        {
            var service = inUse();
            using var request = new HttpRequestMessage(HttpMethod.Head, service switch
            {
                ApiService.Omdb => OmdbProbeUri,
                ApiService.Wikimedia => WikidataProbeUri,
                _ => ProbeUri,
            });
            if (service == ApiService.Wikimedia) request.Headers.UserAgent.ParseAdd(WikidataClient.UserAgent);
            using var _ = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return false;
        }
    };

    /// <summary>Starts watching for network changes and checks the connection once.</summary>
    public void Start()
    {
        CancellationToken ct;
        lock (_gate)
        {
            if (_disposed || _subscribed) return;
            _subscribed = true;
            ct = _lifetime.Token;
        }

        NetworkChange.NetworkAvailabilityChanged += OnNetworkAvailabilityChanged;
        _ = Task.Run(() => CheckAsync(ct));
    }

    /// <summary>Called by whoever got no answer from the metadata service. Starts the retry loop when not already offline.</summary>
    public void ReportOffline() => SetState(false);

    /// <summary>
    /// Probes in the background, for a caller whose own failure says little about the service: an image host that did
    /// not answer, or a change of the service in use. One probe at a time. A call made during one is covered by it.
    /// </summary>
    public void CheckSoon()
    {
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;

        CancellationToken ct;
        lock (_gate)
        {
            if (_disposed)
            {
                Volatile.Write(ref _checking, 0);
                return;
            }

            ct = _lifetime.Token;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await CheckAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref _checking, 0);
            }
        });
    }

    /// <summary>Probes now and applies the answer.</summary>
    public async Task CheckAsync(CancellationToken ct)
    {
        if (await ProbeAsync(ct).ConfigureAwait(false)) SetState(true);
        else SetState(false);
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }

        NetworkChange.NetworkAvailabilityChanged -= OnNetworkAvailabilityChanged;
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void OnNetworkAvailabilityChanged(object? sender, NetworkAvailabilityEventArgs e)
    {
        if (e.IsAvailable)
        {
            CancellationToken ct;
            lock (_gate)
            {
                if (_disposed) return;
                ct = _lifetime.Token;
            }

            _ = Task.Run(() => CheckAsync(ct));
        }
        else SetState(false);
    }

    private async Task<bool> ProbeAsync(CancellationToken ct)
    {
        try
        {
            return await _probe(ct).ConfigureAwait(false);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void SetState(bool online)
    {
        bool changed;
        bool startLoop;
        CancellationToken ct;
        lock (_gate)
        {
            if (_disposed) return;
            changed = _online != online;
            _online = online;
            startLoop = !online && !_retrying;
            if (startLoop) _retrying = true;
            ct = _lifetime.Token;
        }

        _hub.SetOnline(online);
        if (startLoop) _ = Task.Run(() => RetryAsync(ct));
        if (changed) Changed?.Invoke(online);
    }

    private async Task RetryAsync(CancellationToken ct)
    {
        try
        {
            while (true)
            {
                await Task.Delay(RetryInterval, _time, ct).ConfigureAwait(false);
                if (!await ProbeAsync(ct).ConfigureAwait(false)) continue;

                lock (_gate) _retrying = false;
                SetState(true);
                return;
            }
        }
        catch (OperationCanceledException)
        {
            // Disposed.
        }
    }
}
