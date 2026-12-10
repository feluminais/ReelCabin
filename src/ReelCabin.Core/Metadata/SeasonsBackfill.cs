using ReelCabin.Core.Activity;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Stores the episodes of every regular season a library show has but the library does not, such as the seasons the
/// files skip, so they are listed as having no file. It reads the seasons from the show's stored details and fetches
/// only the seasons. A run goes through every show, one at a time and as background requests. When TMDB's request
/// limit stops a run, it runs again by itself once the limit frees up. When the source cannot be asked for another
/// reason, it stops and carries on at the next run. A show page fills its own show at once with <see cref="FillAsync"/>.
/// </summary>
public sealed class SeasonsBackfill(MetadataCache cache, TitleStore titles, ActivityHub hub, TimeProvider? time = null) : IDisposable
{
    /// <summary>How long a run stopped by the request limit waits when the limit does not say when it frees up.</summary>
    public static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(10);

    // Past the moment the limit frees up, so the run that follows does not meet it again.
    private static readonly TimeSpan Margin = TimeSpan.FromSeconds(5);

    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Lock _gate = new();
    private Task<int>? _running;
    private ITimer? _retry;
    private bool _disposed;

    /// <summary>Raised on a background thread when a run started by itself, after the request limit, stored seasons.</summary>
    public event Action? Stored;

    /// <summary>One run at a time: a call made while one is going gets that run.</summary>
    /// <returns>How many shows got seasons.</returns>
    public Task<int> RunAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return _running;

            return _running = Task.Run(() => FetchAsync(ct), ct);
        }
    }

    /// <summary>
    /// Stores the missing regular seasons of one library show, as the owner's own requests: the show is on screen. When
    /// the source cannot be asked, it stops with what it stored by then.
    /// </summary>
    /// <param name="key">The show's TMDB id.</param>
    /// <returns>True when a season was stored.</returns>
    public async Task<bool> FillAsync(int titleId, int key, CancellationToken ct) =>
        (await FillShowAsync(titleId, key, ct).ConfigureAwait(false)).Added;

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _retry?.Dispose();
            _retry = null;
        }
    }

    private async Task<int> FetchAsync(CancellationToken ct)
    {
        using var background = ApiBudget.BackgroundScope();
        var done = 0;
        foreach (var (titleId, key) in titles.KeyedShows())
        {
            var (added, stopped) = await FillShowAsync(titleId, key, ct).ConfigureAwait(false);
            if (added) done++;
            if (stopped is null) continue;

            if (stopped.Reason == UnavailableReason.RateLimited) RetryLater(stopped.RetryAt, ct);
            return done;
        }

        return done;
    }

    // Stopped is set when the source cannot be asked at all, which the shows after this one would meet too.
    private async Task<(bool Added, MetadataUnavailableException? Stopped)> FillShowAsync(int titleId, int key, CancellationToken ct)
    {
        if (cache.Stored(key, TitleKind.Show) is not { } show) return (false, null);

        var held = titles.StoredSeasons(titleId);
        var added = false;
        foreach (var number in show.SeasonNumbers.Where(n => n > 0 && !held.Contains(n)))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var season = await cache.GetSeasonAsync(key, number, ct).ConfigureAwait(false);
                if (season.Episodes.Count == 0) continue; // announced, with no episodes listed yet

                titles.UpsertEpisodes(titleId, season);
                added = true;
            }
            catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.ServerError)
            {
                // This one season, for instance because the source dropped it. The others can still be fetched. One
                // line per season, so a show page that asks each time it opens does not add another.
                hub.Log(ActivityLevel.Warning, $"Couldn't load season {number} of {show.Name}.", e.Message, $"seasons:{key}:{number}");
            }
            catch (MetadataUnavailableException e)
            {
                return (added, e);
            }
        }

        return (added, null);
    }

    // One retry is armed at a time: a later stop moves it. The run it starts may stop and arm the next.
    private void RetryLater(DateTimeOffset? frees, CancellationToken ct)
    {
        var wait = (frees ?? _time.GetUtcNow() + RetryAfter) - _time.GetUtcNow() + Margin;
        lock (_gate)
        {
            if (_disposed) return;

            _retry?.Dispose();
            _retry = _time.CreateTimer(_ => _ = RetryAsync(ct), null, wait < Margin ? Margin : wait, Timeout.InfiniteTimeSpan);
        }
    }

    private async Task RetryAsync(CancellationToken ct)
    {
        try
        {
            if (await RunAsync(ct).ConfigureAwait(false) > 0) Stored?.Invoke();
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Closing.
        }
        catch (Exception e)
        {
            hub.Log(ActivityLevel.Warning, $"Couldn't load show seasons: {e.Message}");
        }
    }
}
