using System.Diagnostics;
using System.Threading.Channels;
using ReelCabin.Core.Library;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Fetches the images a viewer would ask for while TMDB is in reach, so a shared library has its posters and episode
/// stills when it isn't. It asks TMDB's image host only: the stills are those of seasons already stored.
/// </summary>
/// <param name="library">The owner's library: hidden titles are left out.</param>
/// <param name="titles">Which TMDB show each title is.</param>
/// <param name="stored">The seasons fetched so far.</param>
/// <param name="images">Where the files go, and whether there is room.</param>
/// <param name="connectivity">Says whether to try.</param>
/// <param name="time">The clock, or null for the real one.</param>
public sealed class ImagePrefetch(
    LocalLibrary library, TitleStore titles, MetadataCacheStore stored, ImageCache images, Connectivity connectivity,
    TimeProvider? time = null)
{
    private const int PosterWidth = 342;
    private const int StillWidth = 300;

    // A scan changes the library many times over, and one pass after it covers them all.
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(10);

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <summary>One pass: whatever is missing, until it is all there, TMDB goes out of reach or the cache is full.</summary>
    /// <returns>When to go on, after a host asked to be left alone. Null when none did.</returns>
    public async Task<DateTimeOffset?> RunAsync(CancellationToken ct)
    {
        if (!connectivity.IsOnline) return null;

        DateTimeOffset? paused = null;
        foreach (var (path, width) in Wanted())
        {
            ct.ThrowIfCancellationRequested();
            if (images.Has(path, width)) continue;
            if (!connectivity.IsOnline || !images.HasRoom()) return null;

            await images.GetAsync(path, width, ct).ConfigureAwait(false); // asks for nothing while its host is paused
            paused = images.PausedUntil(path) ?? paused;
        }

        return paused;
    }

    /// <summary>
    /// Runs a pass shortly after the call, then after each change to the library, each return of the connection and
    /// each pause of a host, until <paramref name="ct"/> ends it. It never throws.
    /// </summary>
    public async Task KeepAsync(CancellationToken ct)
    {
        // One waiting request stands for any number of them.
        var wanted = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        void Ask() => wanted.Writer.TryWrite(true);
        void OnConnectivity(bool online)
        {
            if (online) Ask();
        }

        ITimer? goOn = null;
        library.ContentChanged += Ask;
        connectivity.Changed += OnConnectivity;
        try
        {
            Ask();
            await foreach (var _ in wanted.Reader.ReadAllAsync(ct).ConfigureAwait(false))
            {
                await Task.Delay(Settle, _time, ct).ConfigureAwait(false);
                wanted.Reader.TryRead(out var _);
                try
                {
                    if (await Task.Run(() => RunAsync(ct), ct).ConfigureAwait(false) is { } until)
                    {
                        var wait = until - _time.GetUtcNow();
                        goOn?.Dispose();
                        goOn = _time.CreateTimer(_ => Ask(), null, wait > TimeSpan.Zero ? wait : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
                    }
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // Posters are a nicety: the next change tries again. The type alone, since a message can hold a path.
                    Trace.TraceWarning($"Fetching images ahead failed: {e.GetType().Name}");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Sharing stopped.
        }
        finally
        {
            goOn?.Dispose();
            library.ContentChanged -= Ask;
            connectivity.Changed -= OnConnectivity;
        }
    }

    private IEnumerable<(string Path, int Width)> Wanted()
    {
        foreach (var kind in new[] { TitleKind.Movie, TitleKind.Show })
        {
            foreach (var card in library.Titles(kind, TitleSort.Name, includeHidden: false))
            {
                if (card.PosterPath is { } poster) yield return (poster, PosterWidth);
                if (kind != TitleKind.Show || titles.Get(card.TitleId)?.TmdbId is not { } tmdbId) continue;

                foreach (var season in titles.StoredSeasons(card.TitleId))
                {
                    if (stored.GetSeason(CacheScope.Library, tmdbId, season) is not { } found) continue;

                    foreach (var episode in found.Details.Episodes)
                    {
                        if (episode.StillPath is { } still) yield return (still, StillWidth);
                    }
                }
            }
        }
    }
}
