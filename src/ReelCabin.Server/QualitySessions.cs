using System.Security.Cryptography;
using ReelCabin.Addons;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;
using ReelCabin.Core.Remote;

namespace ReelCabin.Server;

/// <summary>One device playing one file at a lower quality. <see cref="QualitySessions"/> guards every member that changes.</summary>
internal sealed class QualitySession(RequestViewer who, ReachableFile file, string choice, IQualityAddon module)
{
    /// <summary>Random, though only the device that opened the session can use it.</summary>
    public string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public int UserId { get; } = who.Account.Id;

    public int DeviceId { get; } = who.Device.Id;

    public int FileId { get; } = file.FileId;

    public string Path { get; } = file.FullPath;

    public string Choice { get; } = choice;

    public IQualityAddon Module { get; } = module;

    /// <summary>Null until the module has opened it. Nobody knows the session's id before that.</summary>
    public IQualityPlayback? Playback { get; set; }

    /// <summary>It holds one of the <see cref="ConversionSlots"/>. Of a device's sessions, only the newest can.</summary>
    public bool Converting { get; set; }

    /// <summary>The one the device opened after this, which converts in its place.</summary>
    public QualitySession? Next { get; set; }

    /// <summary>Ends the requests that wait for the module when <see cref="Next"/> takes over.</summary>
    public CancellationTokenSource GivingWay { get; set; } = new();

    public int OpenRequests { get; set; }

    public long LastUsed { get; set; }
}

/// <summary>
/// The playbacks at a lower quality. <see cref="StreamRegistry"/> decides who may stream and shows them in Watching now.
/// This holds what the module keeps for each, and tells it to stop working when its viewer goes quiet. A session outlives
/// that: a viewer who comes back from a long pause goes on, and every request is checked again anyway.
/// </summary>
/// <param name="addon">The quality module, or null while none is on.</param>
internal sealed class QualitySessions(
    Func<IQualityAddon?>? addon, StreamRegistry streams, AccountService service, ConversionSlots slots, TimeProvider time) : IDisposable
{
    private const int MostOffers = 500;
    private const int LooksAtOnce = 2;

    // A player asks for the next part every few seconds, so this long without one means it has stopped or has plenty.
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

    // Overnight. A session at rest costs the PC a little memory.
    private static readonly TimeSpan Keep = TimeSpan.FromHours(12);
    private static readonly TimeSpan CheckKeptEvery = TimeSpan.FromMinutes(30);

    // Inside the 30 s a client waits for a stream's headers, so it hears a reason.
    private static readonly TimeSpan WaitLimit = TimeSpan.FromSeconds(25);

    // The reply about a file waits this long. A drive that is still spinning up answers the next one.
    private static readonly TimeSpan OfferWait = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan LookLimit = TimeSpan.FromSeconds(30);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, QualitySession> _sessions = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (IQualityAddon Module, string Version, Task<QualitySource?> Source)> _looks = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _looking = new(LooksAtOnce);
    private readonly CancellationTokenSource _stopping = new();
    private Task _ending = Task.CompletedTask;
    private ITimer? _check;
    private bool _closed;

    /// <summary>The quality module, or null while none is on.</summary>
    public IQualityAddon? Module => addon?.Invoke();

    /// <summary>Completes once every session ended so far has let go of its process and files.</summary>
    public Task Settled
    {
        get
        {
            lock (_gate) return _ending;
        }
    }

    public void Start()
    {
        streams.Ended += OnStreamEnded;
        service.DeviceSignedOut += EndDevice;
        service.AccountClosed += EndAccount;
    }

    public void Dispose()
    {
        streams.Ended -= OnStreamEnded;
        service.DeviceSignedOut -= EndDevice;
        service.AccountClosed -= EndAccount;
        lock (_gate) _closed = true;
        _stopping.Cancel();
        End(_ => true);
    }

    /// <summary>What to tell a client about a file, or null when the module is off, can't use the file or is slow to say.</summary>
    /// <param name="version">Changes when the file does.</param>
    public async Task<QualityOffer?> OfferAsync(string path, string version, CancellationToken ct)
    {
        if (Module is not { } module) return null;

        try
        {
            return await Look(module, path, version).WaitAsync(OfferWait, time, ct) is { } source
                ? new QualityOffer(source.Height, source.BitsPerSecond, [.. source.Choices.Select(c => new QualityOption(c.Id, c.Height, c.BitsPerSecond))])
                : null;
        }
        catch (TimeoutException)
        {
            return null;
        }
    }

    /// <summary>
    /// Starts a playback. The one this device had before rests and stays, so that a change of quality that fails breaks
    /// nothing. It ends when the device closes it or opens a further one.
    /// </summary>
    /// <exception cref="AddonException">Every place is taken, or the module refused.</exception>
    public async Task<QualitySession> OpenAsync(
        RequestViewer who, ReachableFile file, IQualityAddon module, QualityRequest request, CancellationToken ct)
    {
        var session = new QualitySession(who, file, request.Choice, module) { LastUsed = time.GetTimestamp() };
        QualitySession? before;
        lock (_gate)
        {
            if (_closed) throw new AddonException(AddonError.Unavailable);

            before = _sessions.Values.FirstOrDefault(other => other.DeviceId == session.DeviceId && other.Next is null);
            if (before is { Converting: true }) before.Converting = false;
            else if (!slots.TryTake()) throw new AddonException(AddonError.Busy);

            session.Converting = true;
            before?.Next = session;
            _sessions.Add(session.Id, session);
            Arm();
        }

        IQualityPlayback playback;
        try
        {
            if (before is not null)
            {
                End(other => other.Next == before);
                await before.GivingWay.CancelAsync();
                LetRest(before.Playback);
            }

            playback = await module.OpenAsync(request, ct);
        }
        catch
        {
            End(other => other == session);
            throw;
        }

        lock (_gate)
        {
            session.Playback = playback;
            if (_sessions.ContainsKey(session.Id)) return session;
        }

        // Ended while the module was opening it: the device was signed out, or the server is stopping.
        await EndAsync(session);
        throw new AddonException(AddonError.Unavailable);
    }

    /// <summary>The session, when this device opened it and its module is still on.</summary>
    public QualitySession? Find(string id, int deviceId)
    {
        QualitySession? session;
        lock (_gate) session = _sessions.GetValueOrDefault(id);
        return session?.DeviceId == deviceId && session.Playback is not null && ReferenceEquals(session.Module, Module) ? session : null;
    }

    /// <summary>Asks the module for something it may have to convert first.</summary>
    /// <exception cref="AddonException">
    /// Every place is taken, the device opened another one since, the module took too long, or it refused.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="ct"/> fired.</exception>
    public async Task<T> UseAsync<T>(QualitySession session, Func<IQualityPlayback, CancellationToken, Task<T>> read, CancellationToken ct)
    {
        IQualityPlayback playback;
        CancellationToken givingWay;
        lock (_gate)
        {
            if (session.Playback is null || !_sessions.ContainsKey(session.Id)) throw new AddonException(AddonError.Unavailable);
            if (!session.Converting && (session.Next is not null || !slots.TryTake())) throw new AddonException(AddonError.Busy);

            if (!session.Converting)
            {
                session.Converting = true;
                Arm();
            }

            session.OpenRequests++;
            playback = session.Playback;
            givingWay = session.GivingWay.Token;
        }

        using var late = new CancellationTokenSource(WaitLimit, time);
        using var either = CancellationTokenSource.CreateLinkedTokenSource(ct, late.Token, givingWay);
        try
        {
            return await read(playback, either.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && (late.IsCancellationRequested || givingWay.IsCancellationRequested))
        {
            throw new AddonException(AddonError.Busy);
        }
        finally
        {
            lock (_gate)
            {
                session.OpenRequests--;
                session.LastUsed = time.GetTimestamp();
            }
        }
    }

    public void End(QualitySession session) => End(other => other == session);

    private void EndDevice(int deviceId) => End(session => session.DeviceId == deviceId);

    private void EndAccount(int userId) => End(session => session.UserId == userId);

    private void End(Func<QualitySession, bool> which)
    {
        List<QualitySession> ended;
        lock (_gate)
        {
            ended = [.. _sessions.Values.Where(which)];
            foreach (var session in ended)
            {
                _sessions.Remove(session.Id);
                StopConverting(session);
            }

            // With the newest gone, the one before it is what the device plays again.
            foreach (var session in _sessions.Values.Where(session => session.Next is { } next && ended.Contains(next)))
            {
                session.Next = null;
                session.GivingWay = new CancellationTokenSource();
            }

            Arm();
        }

        foreach (var session in ended) _ = EndAsync(session);
    }

    private Task EndAsync(QualitySession session)
    {
        IQualityPlayback? playback;
        lock (_gate) playback = session.Playback;
        if (playback is null) return Task.CompletedTask;

        // On the pool: this can be the UI thread, and the module stops a process here.
        var ending = Task.Run(async () => await playback.DisposeAsync());
        lock (_gate) _ending = _ending.IsCompleted ? ending : Task.WhenAll(_ending, ending);
        return ending;
    }

    // The owner stopped it, access went away, or the viewer went quiet. Its next request finds out which.
    private void OnStreamEnded(StreamSession stream)
    {
        if (!stream.IsDownload) Rest(session => session.DeviceId == stream.DeviceId && session.FileId == stream.FileId);
    }

    private void Rest(Func<QualitySession, bool> which)
    {
        List<IQualityPlayback> resting = [];
        lock (_gate)
        {
            foreach (var session in _sessions.Values.Where(which))
            {
                if (!session.Converting || session.Playback is not { } playback) continue;

                StopConverting(session);
                resting.Add(playback);
            }
        }

        foreach (var playback in resting) LetRest(playback);
    }

    private static void LetRest(IQualityPlayback? playback)
    {
        try
        {
            playback?.Rest();
        }
        catch (AddonException)
        {
            // The module is off, so nothing of it runs.
        }
    }

    // Called with _gate held.
    private void StopConverting(QualitySession session)
    {
        if (!session.Converting) return;

        session.Converting = false;
        slots.Release();
    }

    // Called with _gate held.
    private void Arm()
    {
        if (_closed || _sessions.Count == 0)
        {
            _check?.Dispose();
            _check = null;
            return;
        }

        var next = _sessions.Values.Any(session => session.Converting) ? CheckEvery : CheckKeptEvery;
        _check ??= time.CreateTimer(_ => EndQuietOnes(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        _check.Change(next, Timeout.InfiniteTimeSpan);
    }

    private void EndQuietOnes()
    {
        Rest(session => session.OpenRequests == 0 && time.GetElapsedTime(session.LastUsed) >= Quiet);
        // This also arms the next check.
        End(session => session is { OpenRequests: 0, Playback: not null } && time.GetElapsedTime(session.LastUsed) >= Keep);
    }

    private Task<QualitySource?> Look(IQualityAddon module, string path, string version)
    {
        lock (_gate)
        {
            if (_looks.TryGetValue(path, out var look) && ReferenceEquals(look.Module, module) && look.Version == version) return look.Source;

            if (_looks.Count >= MostOffers) _looks.Clear();
            var source = Task.Run(() => LookAsync(module, path));
            _looks[path] = (module, version, source);
            return source;
        }
    }

    private async Task<QualitySource?> LookAsync(IQualityAddon module, string path)
    {
        using var late = new CancellationTokenSource(LookLimit, time);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(late.Token, _stopping.Token);
        try
        {
            await _looking.WaitAsync(limit.Token);
            try
            {
                return await module.InspectAsync(path, limit.Token);
            }
            finally
            {
                _looking.Release();
            }
        }
        catch (AddonException e) when (e.Error == AddonError.Unreadable)
        {
            return null;
        }
        catch (Exception e) when (e is AddonException or OperationCanceledException)
        {
            // It says nothing about the file, so the next question asks again.
            lock (_gate) _looks.Remove(path);
            return null;
        }
    }
}
