using ReelCabin.Core.Activity;
using ReelCabin.Core.Storage;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Fetches the genres and people of library titles stored without them, one title at a time and as background requests.
/// It stops when TMDB cannot be asked at all and carries on at the next run.
/// </summary>
public sealed class FactsBackfill(MetadataCache cache, TitleStore titles, ActivityHub hub)
{
    private readonly Lock _gate = new();
    // Titles TMDB answered for with an error, asked again only after the app starts again: each run would otherwise ask
    // and log them anew.
    private readonly HashSet<(int TmdbId, TitleKind Kind)> _failed = [];
    private Task<int>? _running;

    /// <summary>One run at a time: a call made while one is going gets that run.</summary>
    /// <returns>How many titles got their facts.</returns>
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
        foreach (var (tmdbId, kind) in titles.WithoutFacts())
        {
            ct.ThrowIfCancellationRequested();
            if (_failed.Contains((tmdbId, kind))) continue;

            try
            {
                if ((await cache.GetFactsAsync(tmdbId, kind, ct).ConfigureAwait(false)).Facts is not { } facts) continue;

                titles.SetFacts(tmdbId, kind, facts);
                done++;
            }
            catch (MetadataUnavailableException e) when (e.Reason == UnavailableReason.ServerError)
            {
                // This one title, for instance because TMDB removed it. The others can still be fetched.
                _failed.Add((tmdbId, kind));
                hub.Log(ActivityLevel.Warning, "A title's genres and cast could not be fetched.", e.Message);
            }
            catch (MetadataUnavailableException)
            {
                break;
            }
        }

        return done;
    }
}
