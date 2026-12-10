using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <summary>
/// The custom order of the Movies and Shows pages: each placed title's place. A title that was never placed has no
/// place and goes before the placed ones, newest first, so the first custom order is the date-added order.
/// </summary>
public sealed class TitleOrderStore(LibraryDatabase db)
{
    /// <summary>Every placed title's place, by title id.</summary>
    public IReadOnlyDictionary<int, int> All()
    {
        using var connection = db.Open();
        return connection.Query<(long TitleId, long Position)>("SELECT title_id, position FROM title_order")
            .ToDictionary(r => (int)r.TitleId, r => (int)r.Position);
    }

    /// <summary>Places the titles in this order. A title that is not named keeps its place, or stays unplaced.</summary>
    public void Reorder(IReadOnlyList<int> titleIds)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        for (var i = 0; i < titleIds.Count; i++)
        {
            connection.Execute(
                """
                INSERT INTO title_order(title_id, position) SELECT id, @place FROM titles WHERE id = @titleId
                ON CONFLICT(title_id) DO UPDATE SET position = excluded.position
                """,
                new { titleId = titleIds[i], place = i + 1 }, transaction);
        }

        transaction.Commit();
    }

    /// <summary>A title's files moved to another title. When none is left on it, the other title takes its place if it has none.</summary>
    internal static void Follow(SqliteConnection connection, SqliteTransaction transaction, int fromTitleId, int toTitleId) =>
        connection.Execute(
            """
            UPDATE OR IGNORE title_order SET title_id = @toTitleId
            WHERE title_id = @fromTitleId
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @fromTitleId)
            """,
            new { fromTitleId, toTitleId }, transaction);
}
