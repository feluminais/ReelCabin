using ReelCabin.Addons;

namespace ReelCabin.Core.Addons;

/// <summary>
/// The module as the app calls it. A problem the module names and a cancellation pass through. Anything else it throws
/// goes to <paramref name="broke"/>, and the caller hears <see cref="AddonError.Unavailable"/>. After that, and after
/// <see cref="Close"/>, the module is not called again.
/// </summary>
internal sealed class GuardedQuality(IQualityAddon inner, Action<Exception> broke) : IQualityAddon
{
    private volatile bool _closed;

    public ReadOnlyMemory<byte> SpeedTestData => Guard(() => inner.SpeedTestData);

    public void Close() => _closed = true;

    public Task StartAsync(IAddonHost host, CancellationToken ct) => throw new NotSupportedException("The manager starts the module itself.");

    public ValueTask DisposeAsync() => throw new NotSupportedException("The manager stops the module itself.");

    public Task<QualitySource?> InspectAsync(string path, CancellationToken ct) => GuardAsync(() => inner.InspectAsync(path, ct), ct);

    public async Task<IQualityPlayback> OpenAsync(QualityRequest request, CancellationToken ct) =>
        new GuardedPlayback(this, await GuardAsync(() => inner.OpenAsync(request, ct), ct).ConfigureAwait(false));

    public async Task<ISmallerCopy> CopyAsync(string path, string choice, CancellationToken ct) =>
        new GuardedCopy(this, await GuardAsync(() => inner.CopyAsync(path, choice, ct), ct).ConfigureAwait(false));

    private async Task<T> GuardAsync<T>(Func<Task<T>> call, CancellationToken ct)
    {
        if (_closed) throw new AddonException(AddonError.Unavailable);

        try
        {
            return await call().ConfigureAwait(false);
        }
        catch (Exception e) when (IsUnexpected(e, ct))
        {
            throw Broken(e);
        }
    }

    private T Guard<T>(Func<T> call)
    {
        if (_closed) throw new AddonException(AddonError.Unavailable);

        try
        {
            return call();
        }
        catch (Exception e) when (IsUnexpected(e, CancellationToken.None))
        {
            throw Broken(e);
        }
    }

    // A module that was closed under a call fails in ways that say nothing about it.
    private bool IsUnexpected(Exception e, CancellationToken ct) =>
        e is not AddonException && !(e is OperationCanceledException && (ct.IsCancellationRequested || _closed));

    private AddonException Broken(Exception e)
    {
        if (!_closed)
        {
            _closed = true;
            broke(e);
        }

        return new AddonException(AddonError.Unavailable, null, e);
    }

    // Ending something is asked for once and goes to the module even when it broke: it may still hold a process or a file.
    private static async ValueTask EndAsync(IAsyncDisposable part)
    {
        try
        {
            await part.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            System.Diagnostics.Trace.TraceWarning($"A module did not end something cleanly: {e}");
        }
    }

    private sealed class GuardedPlayback(GuardedQuality owner, IQualityPlayback playback) : IQualityPlayback
    {
        public string Playlist => owner.Guard(() => playback.Playlist);

        public IReadOnlyList<QualitySubtitle> Subtitles => owner.Guard(() => playback.Subtitles);

        public Task<ReadOnlyMemory<byte>> InitAsync(CancellationToken ct) => owner.GuardAsync(() => playback.InitAsync(ct), ct);

        public Task<ReadOnlyMemory<byte>?> PartAsync(int number, CancellationToken ct) => owner.GuardAsync(() => playback.PartAsync(number, ct), ct);

        public Task<ReadOnlyMemory<byte>?> SubtitleAsync(int number, CancellationToken ct) =>
            owner.GuardAsync(() => playback.SubtitleAsync(number, ct), ct);

        public void Rest()
        {
            if (owner._closed) return;

            owner.Guard(() =>
            {
                playback.Rest();
                return true;
            });
        }

        public ValueTask DisposeAsync() => EndAsync(playback);
    }

    private sealed class GuardedCopy(GuardedQuality owner, ISmallerCopy copy) : ISmallerCopy
    {
        // The server also asks on a timer, where nothing would catch an exception.
        public SmallerCopyState State
        {
            get
            {
                try
                {
                    return owner.Guard(() => copy.State);
                }
                catch (AddonException)
                {
                    return SmallerCopyState.Failed;
                }
            }
        }

        public double Done => owner.Guard(() => copy.Done);

        public string Extension => owner.Guard(() => copy.Extension);

        public long Length => owner.Guard(() => copy.Length);

        public async ValueTask<int> ReadAsync(long offset, Memory<byte> buffer, CancellationToken ct) =>
            await owner.GuardAsync(async () => await copy.ReadAsync(offset, buffer, ct).ConfigureAwait(false), ct).ConfigureAwait(false);

        public ValueTask DisposeAsync() => EndAsync(copy);
    }
}
