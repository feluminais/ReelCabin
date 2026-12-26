using ReelCabin.Core.Activity;
using ReelCabin.Core.Playback;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Reads the kept titles again that were stored without fields a source gives now: the ones from before the fields were
/// collected, and all of them once a source is switched on, or a field only it has. A title that has everything costs no
/// request. A run goes through the titles one at a time and as background requests, stops when a source cannot be asked
/// or keeps failing, and carries on at the next run, which starts by itself after a request limit. A title a source
/// cannot answer for is tried once while the app runs.
/// </summary>
public sealed class FieldsBackfill : IDisposable
{
    private readonly MetadataCache _cache;
    private readonly TitleStore _titles;
    private readonly LimitedRun _runs;
    private readonly WorkPause? _pause;
    private readonly HashSet<(int Key, TitleKind Kind)> _failed = []; // read and written by the one run only

    public FieldsBackfill(MetadataCache cache, TitleStore titles, ActivityHub hub, TimeProvider? time = null, WorkPause? pause = null)
    {
        _cache = cache;
        _titles = titles;
        _pause = pause;
        _runs = new LimitedRun(FetchAsync, "Couldn't load title details", hub, time ?? TimeProvider.System);
    }

    /// <summary>Raised on a background thread when a run started by itself, after the request limit, stored fields.</summary>
    public event Action? Stored
    {
        add => _runs.Changed += value;
        remove => _runs.Changed -= value;
    }

    /// <summary>One run at a time: a call made while one is going gets that run.</summary>
    /// <returns>How many titles were read again.</returns>
    public Task<int> RunAsync(CancellationToken ct) => _runs.RunAsync(ct);

    public void Dispose() => _runs.Dispose();

    private async Task<(int Done, MetadataProblem? Stopped)> FetchAsync(CancellationToken ct)
    {
        var done = 0;
        var streak = new ErrorStreak();
        foreach (var (key, kind) in _titles.Keyed())
        {
            ct.ThrowIfCancellationRequested();
            if (_pause is not null) await _pause.WaitAsync(ct).ConfigureAwait(false);
            if (_failed.Contains((key, kind)) || _cache.Stored(key, kind) is not { } stored) continue;
            if (!_cache.LacksFields(stored))
            {
                // The title's page read it again and stored it, which does not reach the library's own copy.
                if (stored.Facts is { } facts && _titles.Facts(key, kind) != facts)
                {
                    _titles.Upsert(stored);
                    done++;
                }

                continue;
            }

            MetadataProblem? problem;
            try
            {
                var fresh = await _cache.FetchTitleAsync(key, kind, ct).ConfigureAwait(false);
                if (_titles.ByTmdb(key, kind) is not null) _titles.Upsert(fresh); // it may have left the library meanwhile
                done++;
                problem = fresh.Unfilled;
            }
            catch (MetadataUnavailableException e)
            {
                problem = e.Problem;
            }

            if (problem?.IsAboutOneEntry == true) _failed.Add((key, kind));
            if (streak.Ends(problem)) return (done, problem);
        }

        return (done, null);
    }
}
