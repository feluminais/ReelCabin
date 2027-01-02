using ReelCabin.Addons;

namespace ReelCabin.Core.Addons;

/// <summary>The quality module as the app calls it (see <see cref="AddonGuard"/>), with the playbacks and copies it hands out.</summary>
internal sealed class GuardedQuality(IQualityAddon inner, Action<Exception> broke) : AddonGuard(broke), IQualityAddon
{
    public ReadOnlyMemory<byte> SpeedTestData => Guard(() => inner.SpeedTestData);

    public Task<QualitySource?> InspectAsync(string path, CancellationToken ct) => GuardAsync(() => inner.InspectAsync(path, ct), ct);

    public async Task<IQualityPlayback> OpenAsync(QualityRequest request, CancellationToken ct) =>
        new GuardedPlayback(this, await GuardAsync(() => inner.OpenAsync(request, ct), ct).ConfigureAwait(false));

    public async Task<ISmallerCopy> CopyAsync(string path, string choice, CancellationToken ct) =>
        new GuardedCopy(this, await GuardAsync(() => inner.CopyAsync(path, choice, ct), ct).ConfigureAwait(false));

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
            if (owner.IsClosed) return;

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
