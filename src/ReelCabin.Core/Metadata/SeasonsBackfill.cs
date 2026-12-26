using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Stores the episodes of every regular season a library show has but the library does not, such as the seasons the
/// files skip, so they are listed as having no file. It reads the seasons from the show's stored details and fetches
/// only the seasons. A run goes through every show, one at a time and as background requests, and tries a season the
/// source cannot answer for once while the app runs. When TMDB's request limit stops a run, it runs again by itself once
/// the limit frees up. When the source cannot be asked for another reason, or keeps failing, it stops and carries on at
/// the next run. A show page fills its own show at once with <see cref="FillAsync"/>.
/// </summary>
public sealed class SeasonsBackfill : IDisposable
{
    private readonly MetadataCache _cache;
    private readonly TitleStore _titles;
    private readonly ActivityHub _hub;
    private readonly LimitedRun _runs;
    private readonly WorkPause? _pause;
    private readonly HashSet<(int Key, int Season)> _failed = []; // read and written by the one run only

    public SeasonsBackfill(MetadataCache cache, TitleStore titles, ActivityHub hub, TimeProvider? time = null, WorkPause? pause = null)
    {
        _cache = cache;
        _titles = titles;
        _pause = pause;
        _hub = hub;
        _runs = new LimitedRun(FetchAsync, "Couldn't load show seasons", hub, time ?? TimeProvider.System);
    }

    /// <summary>Raised on a background thread when a run started by itself, after the request limit, stored seasons.</summary>
    public event Action? Stored
    {
        add => _runs.Changed += value;
        remove => _runs.Changed -= value;
    }

    /// <summary>One run at a time: a call made while one is going gets that run.</summary>
    /// <returns>How many shows got seasons.</returns>
    public Task<int> RunAsync(CancellationToken ct) => _runs.RunAsync(ct);

    /// <summary>
    /// Stores the missing regular seasons of one library show, as the owner's own requests: the show is on screen, so a
    /// season that failed before is tried again. When the source cannot be asked, it stops with what it stored by then.
    /// </summary>
    /// <param name="key">The show's TMDB id.</param>
    /// <returns>True when a season was stored.</returns>
    public async Task<bool> FillAsync(int titleId, int key, CancellationToken ct) =>
        (await FillShowAsync(titleId, key, new ErrorStreak(), failed: null, ct).ConfigureAwait(false)).Added;

    public void Dispose() => _runs.Dispose();

    private async Task<(int Done, MetadataProblem? Stopped)> FetchAsync(CancellationToken ct)
    {
        var done = 0;
        var streak = new ErrorStreak();
        foreach (var (titleId, key) in _titles.KeyedShows())
        {
            if (_pause is not null) await _pause.WaitAsync(ct).ConfigureAwait(false);
            var (added, stopped) = await FillShowAsync(titleId, key, streak, _failed, ct).ConfigureAwait(false);
            if (added) done++;
            if (stopped is not null) return (done, stopped);
        }

        return (done, null);
    }

    // Stopped is set when the shows after this one would meet the same problem.
    private async Task<(bool Added, MetadataProblem? Stopped)> FillShowAsync(
        int titleId, int key, ErrorStreak streak, HashSet<(int Key, int Season)>? failed, CancellationToken ct)
    {
        if (_cache.Stored(key, TitleKind.Show) is not { } show) return (false, null);

        // One the library holds and the cache doesn't has only the episodes of its files, by the numbers in their names.
        var held = _titles.StoredSeasons(titleId);
        var added = false;
        foreach (var number in show.SeasonNumbers.Where(n => n > 0 && (!held.Contains(n) || _cache.StoredSeason(key, n) is null)))
        {
            ct.ThrowIfCancellationRequested();
            if (failed?.Contains((key, number)) == true) continue;

            try
            {
                var season = await _cache.GetSeasonAsync(key, number, ct).ConfigureAwait(false);
                streak.Answered();
                if (season.Episodes.Count == 0) continue; // announced, with no episodes listed yet

                _titles.UpsertEpisodes(titleId, season);
                added = true;
            }
            catch (MetadataUnavailableException e)
            {
                if (e.IsAboutOneEntry)
                {
                    // This one season, for instance because the source dropped it. The others can still be fetched. One
                    // line per season, so a show page that asks each time it opens does not add another.
                    failed?.Add((key, number));
                    _hub.Log(ActivityLevel.Warning, $"Couldn't load season {number} of {show.Name}.", e.Message, $"seasons:{key}:{number}");
                }

                if (streak.Ends(e.Problem)) return (added, e.Problem);
            }
        }

        return (added, null);
    }
}
