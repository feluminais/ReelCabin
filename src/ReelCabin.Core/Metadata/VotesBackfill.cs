using ReelCabin.Core.Activity;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Refetches library titles whose cached JSON lacks TMDB vote counts, one title at a time as background work.
/// Stops when TMDB cannot be asked at all and resumes on the next run.
/// </summary>
public sealed class VotesBackfill(MetadataCache cache, TitleStore titles, ActivityHub hub)
{
    private readonly Lock _gate = new();
    private readonly HashSet<(int TmdbId, TitleKind Kind)> _attempted = [];
    private Task<int>? _running;

    /// <summary>One run at a time: a call made while one is going gets that run.</summary>
    /// <returns>How many titles got TMDB vote counts.</returns>
    public Task<int> RunAsync(CancellationToken ct)
    {
        lock (_gate)
        {
            if (_running is { IsCompleted: false }) return _running;

            return _running = Task.Run(() => FetchAsync(ct), ct);
        }
    }

    private async Task<int> FetchAsync(CancellationToken ct)
    {
        using var background = ApiBudget.BackgroundScope();
        var done = 0;
        foreach (var key in titles.WithoutTmdbVotes())
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate)
            {
                if (!_attempted.Add(key)) continue;
            }

            try
            {
                if (await cache.BackfillTmdbVotesAsync(key.TmdbId, key.Kind, ct).ConfigureAwait(false))
                    done++;
            }
            catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.ServerError)
            {
                hub.Log(ActivityLevel.Warning, "Couldn't fetch a title's vote count.", e.Message);
            }
            catch (MetadataUnavailableException)
            {
                lock (_gate) _attempted.Remove(key);
                break;
            }
        }

        return done;
    }
}
