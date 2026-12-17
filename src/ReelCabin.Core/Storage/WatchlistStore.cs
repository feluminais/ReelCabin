using ReelCabin.Core.Metadata;
using Dapper;

namespace ReelCabin.Core.Storage;

/// <summary>A watchlist row: which TMDB title was saved, and when (UTC).</summary>
public sealed record SavedTitle(int TmdbId, TitleKind Kind, DateTime Added);

/// <summary>Which titles are on the watchlist. Their details are in the metadata cache, not here.</summary>
public sealed class WatchlistStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<SavedTitle> All()
    {
        using var connection = db.Open();
        return connection.Query<(long TmdbId, string Kind, string AddedAt)>(
                "SELECT tmdb_id, kind, added_at FROM watchlist ORDER BY added_at DESC, tmdb_id")
            .Select(r => new SavedTitle((int)r.TmdbId, r.Kind == "show" ? TitleKind.Show : TitleKind.Movie, FileStore.ParseTime(r.AddedAt)))
            .ToList();
    }

    public SavedTitle? Find(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        var at = connection.ExecuteScalar<string?>(
            "SELECT added_at FROM watchlist WHERE kind = @kind AND tmdb_id = @tmdbId",
            new { kind = TitleStore.KindText(kind), tmdbId });
        return at is null ? null : new SavedTitle(tmdbId, kind, FileStore.ParseTime(at));
    }

    /// <summary>Dates a saved title from now, so plays before count no more.</summary>
    public void Renew(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        connection.Execute(
            "UPDATE watchlist SET added_at = @at WHERE kind = @kind AND tmdb_id = @tmdbId",
            new { kind = TitleStore.KindText(kind), tmdbId, at = FileStore.FormatTime(_time.GetUtcNow()) });
    }

    public bool Contains(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<bool>(
            "SELECT EXISTS (SELECT 1 FROM watchlist WHERE kind = @kind AND tmdb_id = @tmdbId)",
            new { kind = TitleStore.KindText(kind), tmdbId });
    }

    /// <summary>Saving a title that is already saved keeps its first date.</summary>
    public void Add(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        connection.Execute(
            "INSERT OR IGNORE INTO watchlist(kind, tmdb_id, added_at) VALUES (@kind, @tmdbId, @at)",
            new { kind = TitleStore.KindText(kind), tmdbId, at = FileStore.FormatTime(_time.GetUtcNow()) });
    }

    /// <summary>A title that is not in the library leaves its collections too: they knew it only as a watchlist title.</summary>
    public void Remove(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        connection.Execute(
            """
            DELETE FROM watchlist WHERE kind = @kind AND tmdb_id = @tmdbId;
            DELETE FROM collection_saved
            WHERE kind = @kind AND tmdb_id = @tmdbId
              AND NOT EXISTS (SELECT 1 FROM titles WHERE kind = @kind AND tmdb_id = @tmdbId);
            """,
            new { kind = TitleStore.KindText(kind), tmdbId });
    }
}
