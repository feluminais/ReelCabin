using ReelCabin.Addons;

namespace ReelCabin.Core.Addons;

/// <summary>The ratings module as the app calls it (see <see cref="AddonGuard"/>).</summary>
internal sealed class GuardedRatings(IRatingsAddon inner, Action<Exception> broke) : AddonGuard(broke), IRatingsAddon
{
    public Task<IReadOnlyList<Rating>> AllAsync(CancellationToken ct) => GuardAsync(() => inner.AllAsync(ct), ct);

    public Task SaveAsync(Rating rating, CancellationToken ct) => GuardAsync(async () =>
    {
        await inner.SaveAsync(rating, ct).ConfigureAwait(false);
        return true;
    }, ct);

    public Task RemoveAsync(RatingKey key, CancellationToken ct) => GuardAsync(async () =>
    {
        await inner.RemoveAsync(key, ct).ConfigureAwait(false);
        return true;
    }, ct);
}
