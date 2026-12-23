using ReelCabin.Core.Metadata;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <summary>A watchlist row: which TMDB title was saved, and when (UTC).</summary>
public sealed record SavedTitle(int TmdbId, TitleKind Kind, DateTime Added);

/// <summary>What <see cref="WatchlistStore.Remove"/> took away: when the title was saved, and its places in collections.</summary>
public sealed record RemovedPlaces(DateTime Added, IReadOnlyList<(int CollectionId, int Position)> Collections);

/// <summary>
/// Which titles are on one account's watchlist. A saved title has a <c>titles</c> row like any title the app keeps. Its
/// full details are in the metadata cache.
/// </summary>
public sealed class WatchlistStore(LibraryDatabase db, TimeProvider? timeProvider = null, int userId = LibraryDatabase.OwnerId)
{
    private const string Saved = "watchlist w JOIN titles t ON t.id = w.title_id AND w.user_id = @userId";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<SavedTitle> All()
    {
        using var connection = db.Open();
        return connection.Query<(long TmdbId, string Kind, string AddedAt)>(
                $"SELECT t.tmdb_id, t.kind, w.added_at FROM {Saved} WHERE t.tmdb_id IS NOT NULL ORDER BY w.added_at DESC, t.tmdb_id",
                new { userId })
            .Select(r => new SavedTitle((int)r.TmdbId, TitleStore.ParseKind(r.Kind), FileStore.ParseTime(r.AddedAt)))
            .ToList();
    }

    public SavedTitle? Find(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        var at = connection.ExecuteScalar<string?>(
            $"SELECT w.added_at FROM {Saved} WHERE t.kind = @kind AND t.tmdb_id = @tmdbId",
            new { userId, kind = TitleStore.KindText(kind), tmdbId });
        return at is null ? null : new SavedTitle(tmdbId, kind, FileStore.ParseTime(at));
    }

    /// <summary>Dates a saved title from now, so plays before count no more.</summary>
    public void Renew(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        connection.Execute(
            $"UPDATE watchlist SET added_at = @at WHERE user_id = @userId AND title_id = ({TitleOf})",
            new { userId, kind = TitleStore.KindText(kind), tmdbId, at = FileStore.FormatTime(_time.GetUtcNow()) });
    }

    public bool Contains(int tmdbId, TitleKind kind) => Find(tmdbId, kind) is not null;

    /// <summary>
    /// Saves the title, writing its <c>titles</c> row from the details. The owner's save refreshes a row that is there
    /// already. Saving a title that is already saved keeps its first date.
    /// </summary>
    public void Add(TitleDetails details)
    {
        var now = _time.GetUtcNow();
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Put(connection, transaction, details, now, now);
        transaction.Commit();
    }

    /// <summary>
    /// Takes the title off the watchlist. One that is not in the library or the Archive leaves the account's collections
    /// too: they knew it only as a watchlist title. The title is then deleted if nothing else keeps it.
    /// </summary>
    /// <returns>What <see cref="Restore"/> puts back. Null when the title was not on the watchlist.</returns>
    public RemovedPlaces? Remove(int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (connection.ExecuteScalar<int?>(TitleOf, new { kind = TitleStore.KindText(kind), tmdbId }, transaction) is not { } titleId) return null;

        var added = connection.ExecuteScalar<string?>(
            "DELETE FROM watchlist WHERE user_id = @userId AND title_id = @titleId RETURNING added_at", new { userId, titleId }, transaction);
        var collections = connection.Query<(long CollectionId, long Position)>(
            """
            DELETE FROM collection_titles
            WHERE title_id = @titleId
              AND collection_id IN (SELECT id FROM collections WHERE user_id = @userId)
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @titleId)
              AND (SELECT archived_at FROM titles WHERE id = @titleId) IS NULL
            RETURNING collection_id, position
            """,
            new { userId, titleId }, transaction).Select(c => ((int)c.CollectionId, (int)c.Position)).ToList();
        TitleStore.DeleteUnkept(connection, transaction, [titleId]);
        transaction.Commit();
        return added is null ? null : new RemovedPlaces(FileStore.ParseTime(added), collections);
    }

    /// <summary>Puts a removed title back with its first date, and into the account's collections it left that are still there.</summary>
    public void Restore(TitleDetails details, RemovedPlaces places)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var titleId = Put(connection, transaction, details, _time.GetUtcNow(), new DateTimeOffset(places.Added, TimeSpan.Zero));
        foreach (var (collectionId, position) in places.Collections)
        {
            connection.Execute(
                "INSERT OR IGNORE INTO collection_titles(collection_id, title_id, position) SELECT id, @titleId, @position FROM collections WHERE id = @collectionId AND user_id = @userId",
                new { userId, collectionId, titleId, position }, transaction);
        }

        transaction.Commit();
    }

    // Returns the title's id. A row that is there already may be a title of the owner's library, which no other account's
    // save writes to.
    private int Put(SqliteConnection connection, SqliteTransaction transaction, TitleDetails details, DateTimeOffset now, DateTimeOffset added)
    {
        var known = userId == LibraryDatabase.OwnerId
            ? null
            : connection.ExecuteScalar<int?>(TitleOf, new { kind = TitleStore.KindText(details.Kind), tmdbId = details.TmdbId }, transaction);
        var titleId = known ?? TitleStore.Upsert(connection, transaction, details, now);
        connection.Execute(
            "INSERT OR IGNORE INTO watchlist(user_id, title_id, added_at) VALUES (@userId, @titleId, @at)",
            new { userId, titleId, at = FileStore.FormatTime(added) }, transaction);
        return titleId;
    }

    // The id of the title @kind, @tmdbId.
    private const string TitleOf = "SELECT id FROM titles WHERE kind = @kind AND tmdb_id = @tmdbId";
}
