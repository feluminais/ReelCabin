using System.Security.Cryptography;
using ReelCabin.Addons;
using ReelCabin.Core.Accounts;
using ReelCabin.Core.Library;

namespace ReelCabin.Server;

/// <summary>One device's smaller copy of one file. <see cref="SmallerCopies"/> guards every member that changes.</summary>
internal sealed class DeviceCopy(RequestViewer who, ReachableFile file, string version, string choice, IQualityAddon module)
{
    /// <summary>Random. It is also the copy's ETag: another copy of the same film has other bytes.</summary>
    public string Id { get; } = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));

    public int UserId { get; } = who.Account.Id;

    public int DeviceId { get; } = who.Device.Id;

    public int FileId { get; } = file.FileId;

    /// <summary>Of the file it is made from, as it was then.</summary>
    public string Version { get; } = version;

    public string Choice { get; } = choice;

    public IQualityAddon Module { get; } = module;

    /// <summary>Null until the module has begun it. Nobody knows the copy's id before that.</summary>
    public ISmallerCopy? Copy { get; set; }

    /// <summary>
    /// Its place among the streams while it is being made, so the owner sees it and can stop it. Null once it is done, when
    /// each request for its bytes has a place of its own.
    /// </summary>
    public StreamLease? Lease { get; set; }

    public int OpenRequests { get; set; }

    public long LastUsed { get; set; }
}

/// <summary>
/// The smaller copies being made or waiting to be downloaded, one for each device. A copy takes a place among the
/// conversions while it is made, and until it is done it also goes when the owner stops it or the device loses the file.
/// It goes at any time when its device closes it, wants another, is signed out, or asks for nothing in <see cref="Keep"/>.
/// </summary>
internal sealed class SmallerCopies(StreamRegistry streams, AccountService service, ConversionSlots slots, TimeProvider time) : IDisposable
{
    private static readonly TimeSpan Keep = TimeSpan.FromMinutes(30);

    // Inside the time after which the registry ends a stream that sends nothing.
    private static readonly TimeSpan CheckEvery = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private readonly Dictionary<string, DeviceCopy> _copies = new(StringComparer.Ordinal);
    private Task _ending = Task.CompletedTask;
    private ITimer? _check;
    private bool _closed;

    /// <summary>Completes once every copy ended so far has let go of its process and file.</summary>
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
        End(_ => true);
    }

    /// <summary>The copy this device has of that version of the file at that quality, unless it failed.</summary>
    public DeviceCopy? Find(int deviceId, int fileId, string version, string choice, IQualityAddon module) => Use(copy =>
        copy.DeviceId == deviceId && copy.FileId == fileId && copy.Version == version && copy.Choice == choice
        && ReferenceEquals(copy.Module, module) && copy.Copy!.State != SmallerCopyState.Failed);

    /// <summary>The copy, when this device asked for it and its module is still on.</summary>
    public DeviceCopy? Find(string id, int deviceId, IQualityAddon? module) =>
        Use(copy => copy.Id == id && copy.DeviceId == deviceId && ReferenceEquals(copy.Module, module));

    /// <summary>Begins a copy, in place of the one this device had.</summary>
    /// <param name="lease">Its place among the streams. This takes it over, also when it fails.</param>
    /// <exception cref="AddonException">Every place is taken, or the module refused.</exception>
    public async Task<DeviceCopy> BeginAsync(
        RequestViewer who, ReachableFile file, string version, string choice, IQualityAddon module, StreamLease lease, CancellationToken ct)
    {
        var copy = new DeviceCopy(who, file, version, choice, module) { LastUsed = time.GetTimestamp(), Lease = lease };
        // One still being made holds the place this one needs.
        End(other => other.DeviceId == copy.DeviceId && other.Lease is not null);
        lock (_gate)
        {
            if (_closed || !slots.TryTake(forCopy: true))
            {
                lease.Dispose();
                throw new AddonException(_closed ? AddonError.Unavailable : AddonError.Busy);
            }

            _copies.Add(copy.Id, copy);
            Arm();
        }

        End(other => other.DeviceId == copy.DeviceId && other != copy);
        ISmallerCopy made;
        try
        {
            made = await module.CopyAsync(file.FullPath, choice, ct);
        }
        catch
        {
            End(copy);
            throw;
        }

        lock (_gate)
        {
            copy.Copy = made;
            if (_copies.ContainsKey(copy.Id)) return copy;
        }

        // Ended while the module was beginning it.
        await EndAsync(copy);
        throw new AddonException(AddonError.Unavailable);
    }

    /// <summary>A request for the copy's bytes has begun, and the copy stays at least until <see cref="Leave"/>.</summary>
    public void Enter(DeviceCopy copy)
    {
        lock (_gate) copy.OpenRequests++;
    }

    public void Leave(DeviceCopy copy)
    {
        lock (_gate)
        {
            copy.OpenRequests--;
            copy.LastUsed = time.GetTimestamp();
        }
    }

    public void End(DeviceCopy copy) => End(other => other == copy);

    private DeviceCopy? Use(Func<DeviceCopy, bool> which)
    {
        lock (_gate)
        {
            var copy = _copies.Values.FirstOrDefault(copy => copy.Copy is not null && which(copy));
            copy?.LastUsed = time.GetTimestamp();
            return copy;
        }
    }

    private void EndDevice(int deviceId) => End(copy => copy.DeviceId == deviceId);

    private void EndAccount(int userId) => End(copy => copy.UserId == userId);

    // The owner stopped it, or the viewer can no longer reach the file.
    private void OnStreamEnded(StreamSession stream) => End(copy => copy.Lease?.Session == stream.Id);

    private void End(Func<DeviceCopy, bool> which)
    {
        List<DeviceCopy> ended;
        lock (_gate)
        {
            ended = [.. _copies.Values.Where(which)];
            foreach (var copy in ended)
            {
                _copies.Remove(copy.Id);
                StopConverting(copy);
            }

            Arm();
        }

        foreach (var copy in ended) _ = EndAsync(copy);
    }

    private Task EndAsync(DeviceCopy copy)
    {
        ISmallerCopy? made;
        lock (_gate) made = copy.Copy;
        if (made is null) return Task.CompletedTask;

        // On the pool: this can be the UI thread, and the module stops a process here.
        var ending = Task.Run(async () => await made.DisposeAsync());
        lock (_gate) _ending = _ending.IsCompleted ? ending : Task.WhenAll(_ending, ending);
        return ending;
    }

    // Called with _gate held.
    private void StopConverting(DeviceCopy copy)
    {
        if (copy.Lease is not { } lease) return;

        copy.Lease = null;
        lease.Dispose();
        slots.Release(fromCopy: true);
    }

    // Called with _gate held.
    private void Arm()
    {
        if (_closed || _copies.Count == 0)
        {
            _check?.Dispose();
            _check = null;
            return;
        }

        _check ??= time.CreateTimer(_ => Check(), null, CheckEvery, CheckEvery);
    }

    private void Check()
    {
        List<Guid> working = [];
        lock (_gate)
        {
            foreach (var copy in _copies.Values.Where(copy => copy is { Lease: not null, Copy: not null }))
            {
                if (copy.Copy!.State == SmallerCopyState.Working) working.Add(copy.Lease!.Session);
                else StopConverting(copy);
            }
        }

        // It sends nothing yet, and a stream that sends nothing would end.
        foreach (var session in working) streams.AddBytes(session, 0);
        End(copy => copy is { OpenRequests: 0, Copy: not null } && time.GetElapsedTime(copy.LastUsed) >= Keep);
    }
}
