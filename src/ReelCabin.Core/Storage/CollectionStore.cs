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

    /// <summary>What matches it is in the collection too. Null when only what was added by hand is.</summary>
    public TitleFilter? Filter { get; init; }
}

/// <summary>
/// An edit named a <see cref="CollectionRow.Revision"/> of the collection that it no longer fits, because another device
/// of the same account changed the collection since. Nothing was saved.
/// </summary>
public sealed class CollectionChangedException() : Exception("The change was not saved because the collection was changed elsewhere. Try again.");

/// <summary>A title in a collection: a library title, a saved one or an archived one.</summary>
/// <param name="Position">Its place in the collection. Equal places go by name.</param>
/// <param name="Key">The title's source key (TMDB's, or an IMDb number). Null for a provisional title.</param>
/// <param name="InLibrary">The title has a file and is not archived.</param>
public sealed record CollectionMember(
    int CollectionId, int TitleId, int Position = 0, int? Key = null, TitleKind Kind = TitleKind.Movie, bool InLibrary = false);

/// <summary>What was done by hand to a title that a collection's filter matches, or did once.</summary>
/// <param name="Position">Its place among the members' places. Null when it was never moved.</param>
/// <param name="LeftOut">It was taken out, and stays out while it matches.</param>
public sealed record CollectionMatch(int CollectionId, int TitleId, int? Position, bool LeftOut);

/// <summary>
/// Collections: named groups of titles that exist only in the database. A title can be in several, and a collection
/// can be empty. A collection holds library titles, saved titles and archived ones, all by their <c>titles</c> row. A
/// title id that no longer exists is skipped. Taking a title out of its last collection deletes it when nothing else
/// keeps it (<see cref="TitleStore.DeleteUnkept"/>). Each collection, and each title in one, has a place: what is added
/// goes last, and a reorder rewrites the places of what it names.
/// <para>
/// A store holds one account's collections and treats another's as unknown. One account can have several devices, so an
/// edit can name the revision it was made on, and is refused with <see cref="CollectionChangedException"/> when it would
/// undo or misread a later change: a new name or a change of titles when the collection was renamed since, and a
/// delete when its name or titles changed since. Adding and taking out titles never clash with each other: both end
/// with what was asked for. The order, the picture, the look, the filter and edits that name no revision are not
/// checked, the last one stays.
/// </para>
/// <para>
/// A collection can keep a filter (Auto-add). The titles that match are not stored here: <see cref="LocalLibrary"/> works
/// them out, and passes what it found to the edits. Only what was done to a match by hand is (<see cref="Matches"/>).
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
                "SELECT id, name, position, poster_path AS PosterPath, color, blur, revision, filter FROM collections WHERE user_id = @userId ORDER BY id", new { userId })
            .Select(r => new CollectionRow((int)r.Id, r.Name, (int)r.Position, r.PosterPath, (int)r.Revision)
            {
                Look = new CollectionLook { Color = r.Color, Blur = (int?)r.Blur },
                Filter = TitleFilter.FromJson(r.Filter),
            })
            .ToList();
    }

    public IReadOnlyList<CollectionMember> Members()
    {
        using var connection = db.Open();
        return connection.Query<MemberRow>(
                $"""
                SELECT c.collection_id AS CollectionId, c.title_id AS TitleId, c.position, t.tmdb_id AS TmdbId, t.kind,
                       t.archived_at IS NULL AND EXISTS (SELECT 1 FROM file_titles f WHERE f.title_id = t.id) AS InLibrary
                FROM collection_titles c JOIN titles t ON t.id = c.title_id
                WHERE c.{Own}
                """,
                new { userId })
            .Select(r => new CollectionMember(
                (int)r.CollectionId, (int)r.TitleId, (int)r.Position, (int?)r.TmdbId, TitleStore.ParseKind(r.Kind), r.InLibrary))
            .ToList();
    }

    public IReadOnlyList<CollectionMatch> Matches()
    {
        using var connection = db.Open();
        return connection.Query<MatchRow>(
                $"SELECT collection_id AS CollectionId, title_id AS TitleId, position, left_out AS LeftOut FROM collection_matches WHERE {Own}", new { userId })
            .Select(r => new CollectionMatch((int)r.CollectionId, (int)r.TitleId, (int?)r.Position, r.LeftOut))
            .ToList();
    }

    /// <summary>Makes a collection holding the titles. None makes an empty one. Returns its id.</summary>
    /// <param name="filter">What matches it is in the collection too.</param>
    /// <exception cref="ArgumentException">The name is blank.</exception>
    public int Create(string name, IReadOnlyCollection<int> titleIds, TitleFilter? filter = null)
    {
        var text = Clean(name);
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM collections WHERE user_id = @userId", new { userId }, transaction) >= MaxCollections)
            throw new InvalidOperationException(string.Create(
                CultureInfo.InvariantCulture, $"There are {MaxCollections:N0} collections already. Delete one to make another."));

        var id = connection.ExecuteScalar<int>(
            """
            INSERT INTO collections(user_id, name, filter, position)
            SELECT @userId, @text, @filter, 1 + COALESCE(MAX(position), 0) FROM collections WHERE user_id = @userId
            RETURNING id
            """,
            new { userId, text, filter = JsonOf(filter) }, transaction);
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

    /// <summary>Removes the collection. Its titles stay, unless nothing else keeps them.</summary>
    /// <returns>The picture its tile showed, which nothing shows any more. Null when it had none.</returns>
    /// <exception cref="CollectionChangedException">Its name or titles changed after <paramref name="revision"/>.</exception>
    public string? Delete(int id, int? revision = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (connection.ExecuteScalar<int?>("SELECT revision FROM collections WHERE id = @id AND user_id = @userId", new { id, userId }, transaction) is not { } now)
            return null;
        if (revision is { } seen && now != seen) throw new CollectionChangedException();

        var titleIds = connection.Query<int>("SELECT title_id FROM collection_titles WHERE collection_id = @id", new { id }, transaction).ToList();
        var poster = connection.ExecuteScalar<string?>("DELETE FROM collections WHERE id = @id RETURNING poster_path", new { id }, transaction);
        TitleStore.DeleteUnkept(connection, transaction, titleIds);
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

    /// <summary>
    /// Sets what the collection adds by itself. Null, or a filter that asks for nothing, turns that off. The titles added
    /// by hand stay, and so does what was done by hand to the matches: a title taken out is out of the next filter's too.
    /// </summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public void SetFilter(int id, TitleFilter? filter)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        if (connection.Execute(
                "UPDATE collections SET filter = @filter WHERE id = @id AND filter IS NOT @filter", new { id, filter = JsonOf(filter) }, transaction) > 0)
            Bump(connection, transaction, id);
        transaction.Commit();
    }

    /// <summary>Adds the titles to the collection. They stay in the other collections they are in.</summary>
    /// <param name="matching">
    /// The titles its filter matches. One of them that was taken out goes back to its place, and one that is in already
    /// stays as it is: neither becomes a title added by hand.
    /// </param>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    /// <exception cref="CollectionChangedException">It was renamed after <paramref name="revision"/>.</exception>
    public void Add(int id, IReadOnlyCollection<int> titleIds, int? revision = null, IReadOnlySet<int>? matching = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        RequireSameName(connection, transaction, id, revision);
        var added = Put(connection, transaction, id, titleIds.Where(titleId => matching?.Contains(titleId) != true).ToList());
        foreach (var titleId in titleIds.Where(titleId => matching?.Contains(titleId) == true))
        {
            added += connection.Execute(
                "UPDATE collection_matches SET left_out = 0 WHERE collection_id = @id AND title_id = @titleId AND left_out = 1", new { id, titleId }, transaction);
        }

        if (added > 0) Bump(connection, transaction, id);
        transaction.Commit();
    }

    /// <summary>Takes the titles out of the collection.</summary>
    /// <param name="matching">The titles its filter matches. They are marked left out, or the filter would put them back.</param>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    /// <exception cref="CollectionChangedException">It was renamed after <paramref name="revision"/>.</exception>
    public void Remove(int id, IReadOnlyCollection<int> titleIds, int? revision = null, IReadOnlySet<int>? matching = null)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        RequireSameName(connection, transaction, id, revision);
        var removed = 0;
        foreach (var titleId in titleIds)
        {
            var place = connection.ExecuteScalar<int?>(
                "DELETE FROM collection_titles WHERE collection_id = @id AND title_id = @titleId RETURNING position", new { id, titleId }, transaction);
            if (place is not null) removed++;
            if (matching?.Contains(titleId) != true) continue;

            removed += connection.Execute(
                """
                INSERT INTO collection_matches(collection_id, title_id, position, left_out)
                SELECT @id, id, @place, 1 FROM titles WHERE id = @titleId
                ON CONFLICT DO UPDATE SET left_out = 1, position = COALESCE(excluded.position, position) WHERE left_out = 0
                """,
                new { id, titleId, place }, transaction);
        }

        if (removed > 0) Bump(connection, transaction, id);
        TitleStore.DeleteUnkept(connection, transaction, titleIds);
        transaction.Commit();
    }

    /// <summary>Adds a saved title, by its source key, to the collection. One with no <c>titles</c> row is skipped.</summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public void AddSaved(int id, int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        var added = connection.Execute(
            $"INSERT OR IGNORE INTO collection_titles(collection_id, title_id, position) SELECT @id, id, {NextPlace} FROM titles WHERE {ByKey}",
            new { id, kind = TitleStore.KindText(kind), tmdbId }, transaction);
        ForgetMatches(connection, transaction, id);
        if (added > 0) Bump(connection, transaction, id);
        transaction.Commit();
    }

    public void RemoveSaved(int id, int tmdbId, TitleKind kind)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        if (connection.ExecuteScalar<int?>($"SELECT id FROM titles WHERE {ByKey}", new { kind = TitleStore.KindText(kind), tmdbId }, transaction)
            is not { } titleId) return;

        var removed = connection.Execute(
            "DELETE FROM collection_titles WHERE collection_id = @id AND title_id = @titleId", new { id, titleId }, transaction);
        if (removed > 0) Bump(connection, transaction, id);
        TitleStore.DeleteUnkept(connection, transaction, [titleId]);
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

    /// <summary>Puts the collection's titles, added by hand or matching, in this order. A title that is not named keeps its place.</summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public void ReorderTitles(int id, IReadOnlyList<int> titleIds)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        for (var i = 0; i < titleIds.Count; i++)
        {
            var title = new { id, titleId = titleIds[i], place = i + 1 };
            if (connection.Execute(
                    "UPDATE collection_titles SET position = @place WHERE collection_id = @id AND title_id = @titleId", title, transaction) > 0) continue;

            connection.Execute(
                """
                INSERT INTO collection_matches(collection_id, title_id, position)
                SELECT c.id, t.id, @place FROM collections c JOIN titles t ON t.id = @titleId WHERE c.id = @id AND c.filter IS NOT NULL
                ON CONFLICT DO UPDATE SET position = excluded.position
                """,
                title, transaction);
        }

        transaction.Commit();
    }

    /// <summary>Puts the collection's saved titles, by their source keys, in this order. One that is not named keeps its place.</summary>
    /// <exception cref="ArgumentException">There is no such collection.</exception>
    public void ReorderSaved(int id, IReadOnlyList<(int TmdbId, TitleKind Kind)> saved)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        Require(connection, transaction, id);
        for (var i = 0; i < saved.Count; i++)
        {
            connection.Execute(
                $"UPDATE collection_titles SET position = @place WHERE collection_id = @id AND title_id = (SELECT id FROM titles WHERE {ByKey})",
                new { id, kind = TitleStore.KindText(saved[i].Kind), tmdbId = saved[i].TmdbId, place = i + 1 }, transaction);
        }

        transaction.Commit();
    }

    /// <summary>
    /// A title's files moved to another title (a fixed match, or a file named only after itself being identified).
    /// When none is left on it, the other title takes its place in each collection, and leaves the ones the other title
    /// is in already. Taken out of a filter's matches, it stays out as the other title.
    /// </summary>
    internal static void Follow(SqliteConnection connection, SqliteTransaction transaction, int fromTitleId, int toTitleId) =>
        connection.Execute(
            """
            UPDATE OR IGNORE collection_titles SET title_id = @toTitleId
            WHERE title_id = @fromTitleId
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @fromTitleId);
            DELETE FROM collection_titles
            WHERE title_id = @fromTitleId
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @fromTitleId);
            UPDATE OR IGNORE collection_matches SET title_id = @toTitleId
            WHERE title_id = @fromTitleId
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @fromTitleId);
            """,
            new { fromTitleId, toTitleId }, transaction);

    // The rows of collection_titles that are in this account's collections.
    private const string Own = "collection_id IN (SELECT id FROM collections WHERE user_id = @userId)";

    // The titles row with the source key @tmdbId and kind @kind.
    private const string ByKey = "kind = @kind AND tmdb_id = @tmdbId";

    // The place after the last one in the collection @id.
    private const string NextPlace =
        """
        (SELECT 1 + COALESCE(MAX(position), 0) FROM (
            SELECT position FROM collection_titles WHERE collection_id = @id UNION ALL SELECT position FROM collection_matches WHERE collection_id = @id))
        """;

    private static string? JsonOf(TitleFilter? filter) => filter is { IsEmpty: false } ? filter.ToJson() : null;

    // A title added by hand has its place in collection_titles, and nothing else to remember.
    private static void ForgetMatches(SqliteConnection connection, SqliteTransaction transaction, int id) => connection.Execute(
        "DELETE FROM collection_matches WHERE collection_id = @id AND title_id IN (SELECT title_id FROM collection_titles WHERE collection_id = @id)",
        new { id }, transaction);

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

        ForgetMatches(connection, transaction, id);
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
        public string? Filter { get; set; }
    }

    private sealed class MatchRow
    {
        public long CollectionId { get; set; }
        public long TitleId { get; set; }
        public long? Position { get; set; }
        public bool LeftOut { get; set; }
    }

    private sealed class MemberRow
    {
        public long CollectionId { get; set; }
        public long TitleId { get; set; }
        public long Position { get; set; }
        public long? TmdbId { get; set; }
        public string Kind { get; set; } = "";
        public bool InLibrary { get; set; }
    }
}
