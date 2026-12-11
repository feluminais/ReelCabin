using System.Globalization;
using ReelCabin.Core.Library;
using ReelCabin.Core.Metadata;
using Dapper;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <param name="Position">Its place among the collections. Equal places go by name.</param>
/// <param name="PosterPath">The picture its tile shows, kept in <see cref="CustomPosters"/>. Null shows its titles' posters.</param>
/// <param name="Revision">Counts the changes of the collection's name and titles. An edit names the one it was made on.</param>
public sealed record CollectionRow(int Id, string Name, int Position = 0, string? PosterPath = null, int Revision = 1)
{
    public CollectionLook Look { get; init; } = new();
}

/// <summary>
/// An edit named a <see cref="CollectionRow.Revision"/> of the collection that it no longer fits, because another device
/// of the same account changed the collection since. Nothing was saved.
/// </summary>
public sealed class CollectionChangedException() : Exception("The change was not saved because the collection was changed elsewhere. Try again.");

/// <summary>A library title in a collection.</summary>
/// <param name="Position">Its place in the collection, counted together with the watchlist titles. Equal places go by name.</param>
public sealed record CollectionMember(int CollectionId, int TitleId, int Position = 0);

/// <summary>A watchlist title in a collection, by its TMDB id: it has no library title while its files are not here.</summary>
public sealed record CollectionSavedMember(int CollectionId, int TmdbId, TitleKind Kind, int Position = 0);

/// <summary>
/// Collections: named groups of titles that exist only in the database. A title can be in several, and a collection
/// can be empty. A collection holds library titles and watchlist titles. The two are kept apart because a watchlist
/// title has no library row. A title id that no longer exists is skipped. Each collection, and each title in one, has
/// a place: what is added goes last, and a reorder rewrites the places of what it names.
/// <para>
/// A store holds one account's collections and treats another's as unknown. One account can have several devices, so an
/// edit can name the revision it was made on, and is refused with <see cref="CollectionChangedException"/> when it would
/// undo or misread a later change: a new name or a change of titles when the collection was renamed since, and a
/// delete when its name or titles changed since. Adding and taking out titles never clash with each other: both end
/// with what was asked for. The order, the picture, the look and edits that name no revision are not checked, the last one stays.
/// </para>
/// </summary>
/// <param name="db">The library's database.</param>
/// <param name="userId">The account whose collections these are.</param>
public sealed class CollectionStore(LibraryDatabase db, int userId = LibraryDatabase.OwnerId)
{
    /// <summary>The longest name. The dialogs stop at it too. This holds for every other caller.</summary>
    public const int MaxNameLength = 100;

    /// <summary>How many collections a library takes: each one is a tile on its page and a line in every card's menu.</summary>
    public const int MaxCollections = 1_000;

    public IReadOnlyList<CollectionRow> All()
    {
        using var connection = db.Open();
        return connection.Query<Row>(
                "SELECT id, name, position, poster_path AS PosterPath, color, blur, revision FROM collections WHERE user_id = @userId ORDER BY id", new { userId })
            .Select(r => new CollectionRow((int)r.Id, r.Name, (int)r.Position, r.PosterPath, (int)r.Revision)
            {
                Look = new CollectionLook { Color = r.Color, Blur = (int?)r.Blur },
            })
            .ToList();
    }

    public IReadOnlyList<CollectionMember> Members()
    {
        using var connection = db.Open();
        return connection.Query<MemberRow>($"SELECT collection_id AS CollectionId, title_id AS TitleId, position FROM collection_titles WHERE {Own}", new { userId })
            .Select(r => new CollectionMember((int)r.CollectionId, (int)r.TitleId, (int)r.Position))
            .ToList();
    }

    public IReadOnlyList<CollectionSavedMember> Saved()
    {
        using var connection = db.Open();
        return connection.Query<SavedRow>($"SELECT collection_id AS CollectionId, kind, tmdb_id AS TmdbId, position FROM collection_saved WHERE {Own}", new { userId })
            .Select(r => new CollectionSavedMember(
                (int)r.CollectionId, (int)r.TmdbId, r.Kind == "show" ? TitleKind.Show : TitleKind.Movie, (int)r.Position))
            .ToList();
    }

    /// <summary>Makes a collection holding the titles. None makes an empty one. Returns its id.</summary>
    /// <exception cref="ArgumentException">The name is blank.</exception>
    public int Create(string name, IReadOnlyCollection<int> titleIds)
    {
        var text = Clean(name);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM collections WHERE user_id = @userId", new { userId }, transaction) >= MaxCollections)
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture, $"There are {MaxCollections:N0} collections already. Delete one to make another."));

        var id = connection.ExecuteScalar<int>(
            """
            INSERT INTO collections(user_id, name, position)
            SELECT @userId, @text, 1 + COALESCE(MAX(position), 0) FROM collections WHERE user_id = @userId
            RETURNING id
            """,
            new { userId, text }, transaction);
        Put(connection, transaction, id, titleIds);
        transaction.Commit();
        return id;
    }

    /// <summary>Renames the collection. Its current name changes nothing, whatever the revision.</summary>
    /// <exception cref="ArgumentException">The name is blank, or there is no such collection.</exception>
    /// <exception cref="CollectionChangedException">It was renamed after <paramref name="revision"/>.</exception>
    public void Rename(int id, string name, int? revision = null)
    {
        var text = Clean(name);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        if (connection.ExecuteScalar<string>("SELECT name FROM collections WHERE id = @id", new { id }, transaction) == text) return;

        RequireSameName(connection, transaction, id, revision);
        connection.Execute(
            "UPDATE collections SET name = @text, revision = revision + 1, name_revision = revision + 1 WHERE id = @id", new { id, text }, transaction);
        transaction.Commit();
    }

    /// <summary>Removes the collection. Its titles stay.</summary>
    /// <returns>The picture its tile showed, which nothing shows any more. Null when it had none.</returns>
    /// <exception cref="CollectionChangedException">Its name or titles changed after <paramref name="revision"/>.</exception>
    public string? Delete(int id, int? revision = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (connection.ExecuteScalar<int?>("SELECT revision FROM collections WHERE id = @id AND user_id = @userId", new { id, userId }, transaction) is not { } now)
            return null;
        if (revision is { } seen && now != seen) throw new CollectionChangedException();

        var poster = connection.ExecuteScalar<string?>("DELETE FROM collections WHERE id = @id RETURNING poster_path", new { id }, transaction);
        transaction.Commit();
        return poster;
    }

    /// <summary>Sets the picture the collection's tile shows. Null goes back to its titles' posters.</summary>
    /// <returns>The picture it showed before, or null.</returns>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public string? SetPoster(int id, string? posterPath)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        var previous = connection.ExecuteScalar<string?>("SELECT poster_path FROM collections WHERE id = @id", new { id }, transaction);
        connection.Execute("UPDATE collections SET poster_path = @posterPath WHERE id = @id", new { id, posterPath }, transaction);
        transaction.Commit();
        return previous;
    }

    /// <summary>Sets how the collection's tile is drawn.</summary>
    /// <exception cref="ArgumentException">There is no such collection, or the look is not one a tile can have.</exception>
    public void SetLook(int id, CollectionLook look)
    {
        if (!look.IsValid) throw new ArgumentException("A folder's color is #RRGGBB and its blur 0 to 100.", nameof(look));

        using var connection = db.Open();
        if (connection.Execute(
                "UPDATE collections SET color = @Color, blur = @Blur WHERE id = @id AND user_id = @userId", new { id, userId, look.Color, look.Blur }) == 0)
            throw Unknown(id);
    }

    /// <summary>Adds the titles to the collection. They stay in the other collections they are in.</summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    /// <exception cref="CollectionChangedException">It was renamed after <paramref name="revision"/>.</exception>
    public void Add(int id, IReadOnlyCollection<int> titleIds, int? revision = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        RequireSameName(connection, transaction, id, revision);
        if (Put(connection, transaction, id, titleIds) > 0) Bump(connection, transaction, id);
        transaction.Commit();
    }

    /// <summary>Takes the titles out of the collection, also where one is in it as a watchlist title.</summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    /// <exception cref="CollectionChangedException">It was renamed after <paramref name="revision"/>.</exception>
    public void Remove(int id, IReadOnlyCollection<int> titleIds, int? revision = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        RequireSameName(connection, transaction, id, revision);
        var removed = 0;
        foreach (var titleId in titleIds)
        {
            removed += connection.Execute(
                """
                DELETE FROM collection_titles WHERE collection_id = @id AND title_id = @titleId;
                DELETE FROM collection_saved
                WHERE collection_id = @id
                  AND EXISTS (SELECT 1 FROM titles t WHERE t.id = @titleId AND t.kind = collection_saved.kind AND t.tmdb_id = collection_saved.tmdb_id);
                """,
                new { id, titleId }, transaction);
        }

        if (removed > 0) Bump(connection, transaction, id);
        transaction.Commit();
    }

    /// <summary>Adds a watchlist title to the collection.</summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public void AddSaved(int id, int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        var added = connection.Execute(
            $"INSERT OR IGNORE INTO collection_saved(collection_id, kind, tmdb_id, position) VALUES (@id, @kind, @tmdbId, {NextPlace})",
            new { id, kind = TitleStore.KindText(kind), tmdbId }, transaction);
        if (added > 0) Bump(connection, transaction, id);
        transaction.Commit();
    }

    public void RemoveSaved(int id, int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        var removed = connection.Execute(
            "DELETE FROM collection_saved WHERE collection_id = @id AND kind = @kind AND tmdb_id = @tmdbId",
            new { id, kind = TitleStore.KindText(kind), tmdbId }, transaction);
        if (removed > 0) Bump(connection, transaction, id);
        transaction.Commit();
    }

    /// <summary>Puts the collections in this order. One that is not named keeps its place.</summary>
    public void Reorder(IReadOnlyList<int> ids)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        for (var i = 0; i < ids.Count; i++)
        {
            connection.Execute("UPDATE collections SET position = @place WHERE id = @id AND user_id = @userId", new { id = ids[i], userId, place = i + 1 }, transaction);
        }

        transaction.Commit();
    }

    /// <summary>
    /// Puts the collection's library titles in this order, also where one is in it as a watchlist title whose files
    /// have arrived. A title that is not named keeps its place.
    /// </summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public void ReorderTitles(int id, IReadOnlyList<int> titleIds)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        for (var i = 0; i < titleIds.Count; i++)
        {
            connection.Execute(
                """
                UPDATE collection_titles SET position = @place WHERE collection_id = @id AND title_id = @titleId;
                UPDATE collection_saved SET position = @place
                WHERE collection_id = @id
                  AND EXISTS (SELECT 1 FROM titles t WHERE t.id = @titleId AND t.kind = collection_saved.kind AND t.tmdb_id = collection_saved.tmdb_id);
                """,
                new { id, titleId = titleIds[i], place = i + 1 }, transaction);
        }

        transaction.Commit();
    }

    /// <summary>Puts the collection's watchlist titles in this order. One that is not named keeps its place.</summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public void ReorderSaved(int id, IReadOnlyList<(int TmdbId, TitleKind Kind)> saved)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        for (var i = 0; i < saved.Count; i++)
        {
            connection.Execute(
                "UPDATE collection_saved SET position = @place WHERE collection_id = @id AND kind = @kind AND tmdb_id = @tmdbId",
                new { id, kind = TitleStore.KindText(saved[i].Kind), tmdbId = saved[i].TmdbId, place = i + 1 }, transaction);
        }

        transaction.Commit();
    }

    /// <summary>
    /// A title's files moved to another title (a fixed match, or a file named only after itself being identified).
    /// When none is left on it, the other title takes its place in each collection it is not in already.
    /// </summary>
    internal static void Follow(SqliteConnection connection, SqliteTransaction transaction, int fromTitleId, int toTitleId) =>
        connection.Execute(
            """
            UPDATE OR IGNORE collection_titles SET title_id = @toTitleId
            WHERE title_id = @fromTitleId
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @fromTitleId)
            """,
            new { fromTitleId, toTitleId }, transaction);

    // The rows of collection_titles and collection_saved that are in this account's collections.
    private const string Own = "collection_id IN (SELECT id FROM collections WHERE user_id = @userId)";

    // The place after the last one in the collection @id, over both of its tables.
    private const string NextPlace =
        """
        (SELECT 1 + COALESCE(MAX(position), 0) FROM (
            SELECT position FROM collection_titles WHERE collection_id = @id
            UNION ALL SELECT position FROM collection_saved WHERE collection_id = @id))
        """;

    /// <returns>How many titles were not in the collection yet.</returns>
    private static int Put(SqliteConnection connection, SqliteTransaction transaction, int id, IReadOnlyCollection<int> titleIds)
    {
        var added = 0;
        foreach (var titleId in titleIds)
        {
            added += connection.Execute(
                $"INSERT OR IGNORE INTO collection_titles(collection_id, title_id, position) SELECT @id, id, {NextPlace} FROM titles WHERE id = @titleId",
                new { id, titleId }, transaction);
        }

        return added;
    }

    private void Require(SqliteConnection connection, SqliteTransaction transaction, int id)
    {
        if (connection.ExecuteScalar<int>("SELECT EXISTS (SELECT 1 FROM collections WHERE id = @id AND user_id = @userId)", new { id, userId }, transaction) == 0)
            throw Unknown(id);
    }

    private static void RequireSameName(SqliteConnection connection, SqliteTransaction transaction, int id, int? revision)
    {
        if (revision is { } seen
            && connection.ExecuteScalar<int>("SELECT name_revision FROM collections WHERE id = @id", new { id }, transaction) > seen)
            throw new CollectionChangedException();
    }

    private static void Bump(SqliteConnection connection, SqliteTransaction transaction, int id) =>
        connection.Execute("UPDATE collections SET revision = revision + 1 WHERE id = @id", new { id }, transaction);

    private static string Clean(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("A collection needs a name.", nameof(name));

        var text = name.Trim();
        return text.Length <= MaxNameLength
            ? text
            : throw new ArgumentException($"A collection name takes {MaxNameLength} characters at most.", nameof(name));
    }

    private static ArgumentException Unknown(int id) => new($"There is no collection with id {id}.", nameof(id));

    private sealed class Row
    {
        public long Id { get; set; }
        public string Name { get; set; } = "";
        public long Position { get; set; }
        public string? PosterPath { get; set; }
        public string? Color { get; set; }
        public long? Blur { get; set; }
        public long Revision { get; set; }
    }

    private sealed class MemberRow
    {
        public long CollectionId { get; set; }
        public long TitleId { get; set; }
        public long Position { get; set; }
    }

    private sealed class SavedRow
    {
        public long CollectionId { get; set; }
        public string Kind { get; set; } = "";
        public long TmdbId { get; set; }
        public long Position { get; set; }
    }
}
