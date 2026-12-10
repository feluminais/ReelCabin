namespace ReelCabin.Core.Metadata;

/// <summary>
/// The ids one title is known by. <paramref name="Key"/> is the int the app keys the title with. The others are what
/// the sources know it by, null where that is not known.
/// </summary>
public sealed record TitleIds(int Key, TitleKind Kind, string? ImdbId, int? TmdbId)
{
    /// <summary>What the key alone says: a key made from an IMDb number gives the IMDb id, any other is the TMDB id.</summary>
    public static TitleIds Of(int key, TitleKind kind) => ImdbKeys.IsImdbKey(key)
        ? new TitleIds(key, kind, ImdbKeys.ToImdb(key), null)
        : new TitleIds(key, kind, null, key);
}
