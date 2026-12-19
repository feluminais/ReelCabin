using ReelCabin.Core.Metadata;
using Dapper;

namespace ReelCabin.Core.Storage;

/// <summary>A watchlist row: which TMDB title was saved, and when (UTC).</summary>
public sealed record SavedTitle(int TmdbId, TitleKind Kind, DateTime Added);

/// <summary>
/// Which titles are on the watchlist. A saved title has a <c>titles</c> row like any title the app keeps. Its full
/// details are in the metadata cache.
/// </summary>
public sealed class WatchlistStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    private const string Saved = "watchlist w JOIN titles t ON t.id = w.title_id";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<SavedTitle> All()
    {
        using var connection = db.Open();
        return connection.Query<(long TmdbId, string Kind, string AddedAt)>(
                $"SELECT t.tmdb_id, t.kind, w.added_at FROM {Saved} WHERE t.tmdb_id IS NOT NULL ORDER BY w.added_at DESC, t.tmdb_id")
            .Select(r => new SavedTitle((int)r.TmdbId, TitleStore.ParseKind(r.Kind), FileStore.ParseTime(r.AddedAt)))
            .ToList();
    }

    public SavedTitle? Find(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        var at = connection.ExecuteScalar<string?>(
            $"SELECT w.added_at FROM {Saved} WHERE t.kind = @kind AND t.tmdb_id = @tmdbId",
            new { kind = TitleStore.KindText(kind), tmdbId });
        return at is null ? null : new SavedTitle(tmdbId, kind, FileStore.ParseTime(at));
    }

    /// <summary>Dates a saved title from now, so plays before count no more.</summary>
    public void Renew(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        connection.Execute(
            $"UPDATE watchlist SET added_at = @at WHERE title_id = ({TitleOf})",
            new { kind = TitleStore.KindText(kind), tmdbId, at = FileStore.FormatTime(_time.GetUtcNow()) });
    }

    public bool Contains(int tmdbId, TitleKind kind) => Find(tmdbId, kind) is not null;

    /// <summary>
    /// Saves the title, writing its <c>titles</c> row from the details (or refreshing the one there). Saving a title
    /// that is already saved keeps its first date.
    /// </summary>
    public void Add(TitleDetails details)
    {
        var now = _time.GetUtcNow();
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var titleId = TitleStore.Upsert(connection, transaction, details, now);
        connection.Execute(
            "INSERT OR IGNORE INTO watchlist(title_id, added_at) VALUES (@titleId, @at)",
            new { titleId, at = FileStore.FormatTime(now) }, transaction);
        transaction.Commit();
    }

    /// <summary>
    /// Takes the title off the watchlist. One that is not in the library or the Archive leaves its collections too: they
    /// knew it only as a watchlist title. The title is then deleted if nothing else keeps it.
    /// </summary>
    public void Remove(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (connection.ExecuteScalar<int?>(TitleOf, new { kind = TitleStore.KindText(kind), tmdbId }, transaction) is not { } titleId) return;

        connection.Execute(
            """
            DELETE FROM watchlist WHERE title_id = @titleId;
            DELETE FROM collection_titles
            WHERE title_id = @titleId
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @titleId)
              AND (SELECT archived_at FROM titles WHERE id = @titleId) IS NULL;
            """,
            new { titleId }, transaction);
        TitleStore.DeleteUnkept(connection, transaction, [titleId]);
        transaction.Commit();
    }

    // The id of the title @kind, @tmdbId.
    private const string TitleOf = "SELECT id FROM titles WHERE kind = @kind AND tmdb_id = @tmdbId";
}
