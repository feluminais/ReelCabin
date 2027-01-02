using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using ReelCabin.Addons;
using ReelCabin.Core.Activity;
using ReelCabin.Core.Metadata;

namespace ReelCabin.Core.Addons;

/// <summary>What can be rated: a title, or an episode of a show, with what is kept to show it once the library has dropped it.</summary>
public sealed record RatingTarget(RatingKey Key, string Name, int? Year, string? PosterPath, string? EpisodeName = null)
{
    public static RatingKey KeyOf(TitleKind kind, int tmdbId, int? season = null, int? episode = null) =>
        new(kind == TitleKind.Movie ? RatedKind.Movie : RatedKind.Show, tmdbId, season, episode);
}

/// <summary>
/// The ratings given on this PC, out of 100, which the ratings module keeps. All of them are in memory while it runs:
/// every card, sort and filter asks for them. Without the module there are none, and <see cref="IsOn"/> is false.
/// </summary>
[SuppressMessage("Design", "CA1001", Justification = "It lives as long as the app, and the semaphore holds nothing to free.")]
public sealed class PersonalRatings
{
    public const int Most = 100;

    private readonly AddonManager _addons;
    private readonly ActivityHub _hub;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _turn = new(1, 1); // one load or edit at a time
    private volatile IRatingsAddon? _module; // the one last asked for its ratings, whether or not it gave them
    private volatile Kept? _kept;

    public PersonalRatings(AddonManager addons, ActivityHub hub, TimeProvider time)
    {
        _addons = addons;
        _hub = hub;
        _time = time;
        addons.Changed += Follow;
        Follow();
    }

    /// <summary>Raised on any thread when a rating changed, and when the module came or went.</summary>
    public event Action? Changed;

    /// <summary>The module runs and its ratings are read, so titles can be rated.</summary>
    public bool IsOn => _kept is not null;

    public IEnumerable<Rating> All => _kept?.ByKey.Values ?? [];

    /// <summary>The rating, from 1 to <see cref="Most"/>, or null.</summary>
    public int? Of(RatingKey? key) => key is not null && _kept?.ByKey.GetValueOrDefault(key) is { } rating ? rating.Value : null;

    /// <summary>Rates something, or takes its rating back with null. False when that failed, which the activity log then says.</summary>
    public async Task<bool> SetAsync(RatingTarget target, int? value)
    {
        ArgumentNullException.ThrowIfNull(target);

        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_kept is not { } kept) return false;
            if (kept.ByKey.GetValueOrDefault(target.Key)?.Value == value) return true;

            if (value is { } given)
            {
                var rating = new Rating(target.Key, Math.Clamp(given, 1, Most), _time.GetUtcNow())
                {
                    Name = target.Name,
                    Year = target.Year,
                    PosterPath = target.PosterPath,
                    EpisodeName = target.EpisodeName,
                };
                await kept.Module.SaveAsync(rating, CancellationToken.None).ConfigureAwait(false);
                _kept = kept with { ByKey = kept.ByKey.SetItem(rating.Key, rating) };
            }
            else
            {
                await kept.Module.RemoveAsync(target.Key, CancellationToken.None).ConfigureAwait(false);
                _kept = kept with { ByKey = kept.ByKey.Remove(target.Key) };
            }
        }
        catch (AddonException e)
        {
            _hub.Log(ActivityLevel.Warning, $"Couldn't save the rating of {target.Name}", e.InnerException?.Message);
            return false;
        }
        finally
        {
            _turn.Release();
        }

        Changed?.Invoke();
        return true;
    }

    // The manager tells from any thread, and in the middle of its own work.
    private void Follow()
    {
        if (!ReferenceEquals(_addons.Ratings, _module)) _ = Task.Run(SyncAsync);
    }

    private async Task SyncAsync()
    {
        await _turn.WaitAsync().ConfigureAwait(false);
        try
        {
            var module = _addons.Ratings;
            if (ReferenceEquals(module, _module)) return;

            (_module, _kept) = (module, null);
            if (module is not null)
            {
                var all = await module.AllAsync(CancellationToken.None).ConfigureAwait(false);
                _kept = new Kept(module, all.Where(r => r.Value is >= 1 and <= Most).DistinctBy(r => r.Key).ToImmutableDictionary(r => r.Key));
            }
        }
        catch (AddonException e)
        {
            // A module that broke says so itself.
            if (e.Error != AddonError.Unavailable) _hub.Log(ActivityLevel.Warning, "Couldn't read the ratings", e.InnerException?.Message);
        }
        finally
        {
            _turn.Release();
        }

        Changed?.Invoke();
        Follow(); // it may have gone or come back meanwhile
    }

    private sealed record Kept(IRatingsAddon Module, ImmutableDictionary<RatingKey, Rating> ByKey);
}
