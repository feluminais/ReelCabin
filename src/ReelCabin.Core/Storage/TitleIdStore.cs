using ReelCabin.Core.Metadata;
using Dapper;

namespace ReelCabin.Core.Storage;

/// <summary>
/// The TMDB ids found for titles keyed by their IMDb number. Every other id of a title can be worked out: a positive
/// key is the TMDB id, and a key made from an IMDb number gives the IMDb id.
/// </summary>
public sealed class TitleIdStore(LibraryDatabase db)
{
    public TitleIds Get(int key, TitleKind kind)
    {
        var ids = TitleIds.Of(key, kind);
        if (!ImdbKeys.IsImdbKey(key)) return ids;

        using var connection = db.Open();
        var tmdbId = connection.ExecuteScalar<long?>(
            "SELECT tmdb_id FROM title_ids WHERE kind = @kind AND key = @key", new { kind = TitleStore.KindText(kind), key });
        return tmdbId is { } found ? ids with { TmdbId = (int)found } : ids;
    }

    /// <summary>Records the TMDB id of a title keyed by its IMDb number, in place of any recorded before.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The key is not made from an IMDb number, or the id is not TMDB's.</exception>
    public void Link(int key, TitleKind kind, int tmdbId)
    {
        if (!ImdbKeys.IsImdbKey(key)) throw new ArgumentOutOfRangeException(nameof(key), key, "Not a key made from an IMDb number.");
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(tmdbId);

        using var connection = db.Open();
        connection.Execute(
            """
            INSERT INTO title_ids(kind, key, tmdb_id) VALUES (@kind, @key, @tmdbId)
            ON CONFLICT(kind, key) DO UPDATE SET tmdb_id = excluded.tmdb_id
            """,
            new { kind = TitleStore.KindText(kind), key, tmdbId });
    }

    /// <summary>The key of every linked title, by its TMDB id. Two keys with one TMDB id are found by the lower key.</summary>
    public IReadOnlyDictionary<(int TmdbId, TitleKind Kind), int> Linked()
    {
        using var connection = db.Open();
        var linked = new Dictionary<(int, TitleKind), int>();
        foreach (var (kind, key, tmdbId) in connection.Query<(string Kind, long Key, long TmdbId)>(
                     "SELECT kind, key, tmdb_id FROM title_ids WHERE tmdb_id IS NOT NULL ORDER BY key DESC"))
        {
            linked[((int)tmdbId, TitleStore.ParseKind(kind))] = (int)key;
        }

        return linked;
    }

    /// <summary>
    /// The titles of the library and the watchlist that are keyed by their IMDb number and have no TMDB id recorded:
    /// OMDb found them, and TMDB was not asked or does not have them.
    /// </summary>
    public IReadOnlyList<(int Key, TitleKind Kind, string Name)> Unlinked()
    {
        using var connection = db.Open();
        return connection.Query<(long Key, string Kind, string Name)>(
                """
                SELECT held.key, held.kind, held.name FROM (
                    SELECT tmdb_id AS key, kind, name FROM titles WHERE tmdb_id < 0
                    UNION
                    SELECT w.tmdb_id, w.kind, json_extract(c.json, '$.name') FROM watchlist w
                        JOIN title_cache c ON c.scope = 'library' AND c.kind = w.kind AND c.tmdb_id = w.tmdb_id
                        WHERE w.tmdb_id < 0) held
                WHERE NOT EXISTS (SELECT 1 FROM title_ids i WHERE i.kind = held.kind AND i.key = held.key AND i.tmdb_id IS NOT NULL)
                """)
            .Select(r => ((int)r.Key, TitleStore.ParseKind(r.Kind), r.Name))
            .ToList();
    }

    /// <summary>
    /// The TMDB keys the library and the watchlist hold titles under, by the key each would have from its IMDb number.
    /// Only <paramref name="imdbKeyed"/> are looked for, and one that is held under its IMDb number itself is left out.
    /// </summary>
    public IReadOnlyDictionary<(int TmdbId, TitleKind Kind), int> TmdbKeyed(IReadOnlyCollection<(int Key, TitleKind Kind)> imdbKeyed)
    {
        var wanted = imdbKeyed.ToHashSet();
        using var connection = db.Open();
        var held = new Dictionary<(int, TitleKind), int>();
        foreach (var (kindText, key, imdbId) in connection.Query<(string Kind, long Key, string ImdbId)>(
                     """
                     SELECT c.kind, c.tmdb_id, json_extract(c.json, '$.imdbId') FROM title_cache c
                     WHERE c.scope = 'library' AND c.tmdb_id > 0 AND json_extract(c.json, '$.imdbId') IS NOT NULL
                       AND (EXISTS (SELECT 1 FROM titles t WHERE t.kind = c.kind AND t.tmdb_id = c.tmdb_id)
                            OR EXISTS (SELECT 1 FROM watchlist w WHERE w.kind = c.kind AND w.tmdb_id = c.tmdb_id))
                     """))
        {
            var kind = TitleStore.ParseKind(kindText);
            if (ImdbKeys.FromImdb(imdbId) is { } number && wanted.Contains((number, kind))) held[(number, kind)] = (int)key;
        }

        if (held.Count == 0) return held;

        foreach (var (kindText, key) in connection.Query<(string Kind, long Key)>(
                     "SELECT kind, tmdb_id FROM titles WHERE tmdb_id < 0 UNION SELECT kind, tmdb_id FROM watchlist WHERE tmdb_id < 0"))
        {
            held.Remove(((int)key, TitleStore.ParseKind(kindText)));
        }

        return held;
    }
}
