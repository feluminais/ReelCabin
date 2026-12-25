using ReelCabin.Core.Activity;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Once a TMDB key is set, gives the titles another source found TMDB's data: each kept title (the library's, the
/// watchlist's, the Archive's) keyed by its IMDb number is looked up on TMDB, and one TMDB has is refreshed, which reads it from TMDB
/// under the key it already has. A title is looked up once while the app runs. One TMDB does not have costs that one
/// request, and so does one TMDB fails on. Requests are background ones. The run stops when TMDB cannot be asked or keeps
/// failing, and the next one carries on.
/// </summary>
/// <param name="stored">The title as the cache holds it. Null when it holds none.</param>
/// <param name="refresh">Fetches the title again and stores it, and says how that ended.</param>
public sealed class TmdbLinkBackfill(
    TitleAssembler assembler,
    TitleStore titles,
    Func<int, TitleKind, TitleDetails?> stored,
    Func<int, TitleKind, CancellationToken, Task<RefreshState>> refresh,
    Func<bool> hasTmdbKey,
    ActivityHub hub)
{
    private readonly Lock _gate = new();
    private readonly HashSet<(int Key, TitleKind Kind)> _notOnTmdb = []; // read and written by the one run only
    private readonly HashSet<(int Key, TitleKind Kind)> _failed = []; // the same
    private Task<int>? _running;

    /// <summary>One run at a time: a call made while one is going gets that run.</summary>
    /// <returns>How many titles were refreshed from TMDB.</returns>
    public Task<int> RunAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return _running;

            return _running = Task.Run(() => LinkAsync(ct), ct);
        }
    }

    private async Task<int> LinkAsync(CancellationToken ct)
    {
        if (!hasTmdbKey()) return 0;

        using var background = ApiBudget.BackgroundScope();
        var done = 0;
        var streak = new ErrorStreak();
        foreach (var (key, kind) in titles.ImdbKeyed())
        {
            ct.ThrowIfCancellationRequested();
            if (_notOnTmdb.Contains((key, kind)) || _failed.Contains((key, kind))) continue;

            try
            {
                if ((await assembler.LinkAsync(key, kind, ct).ConfigureAwait(false)).TmdbId is null)
                {
                    _notOnTmdb.Add((key, kind));
                    streak.Answered();
                    continue;
                }

                // TMDB's already, unless an earlier run found the title and could not read it.
                if (stored(key, kind)?.AnsweredBy(TitleSource.Tmdb) == true) continue;

                var state = await refresh(key, kind, ct).ConfigureAwait(false);
                if (state is RefreshState.Offline or RefreshState.NoKey or RefreshState.KeyRejected or RefreshState.Limited) break;

                if (state == RefreshState.Updated) done++;
                if (state == RefreshState.Failed) _failed.Add((key, kind));
                if (streak.Ends(state == RefreshState.Failed ? new MetadataProblem(UnavailableReason.ServerError) : null)) break;
            }
            catch (MetadataUnavailableException e)
            {
                if (e.IsAboutOneEntry)
                {
                    // This one title. The others can still be looked up.
                    _failed.Add((key, kind));
                    hub.Log(ActivityLevel.Warning, "Couldn't look up a title on TMDB.", e.Message);
                }

                if (streak.Ends(e.Problem)) break;
            }
        }

        return done;
    }
}
