using Dapper;
using ReelCabin.Core.Library;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <param name="PosterPath">The poster chosen for a title. Null keeps TMDB's.</param>
public sealed record OverrideRow(TargetKind Kind, int TargetId, string? DisplayName, bool Hidden, string? PosterPath = null);

/// <summary>
/// The overrides layer: display names, hidden flags and chosen posters the user set over the scanned files. A target
/// is a title, season, episode, file or folder. The table has no foreign key, and the ids are never reused.
/// </summary>
public sealed class OverrideStore(LibraryDatabase db)
{
    public IReadOnlyList<OverrideRow> All()
    {
        using var connection = db.Open();
        return connection.Query<Row>(
                "SELECT target_kind AS Kind, target_id AS TargetId, display_name AS DisplayName, hidden AS Hidden, " +
                "poster_path AS PosterPath FROM overrides")
            .Select(r => new OverrideRow(ParseKind(r.Kind), (int)r.TargetId, r.DisplayName, r.Hidden != 0, r.PosterPath))
            .ToList();
    }

    /// <summary>Sets the display name. Null or blank clears it.</summary>
    public void SetDisplayName(TargetKind kind, int id, string? name)
    {
        var text = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        connection.Execute(
            """
            INSERT INTO overrides(target_kind, target_id, display_name, hidden) VALUES (@kind, @id, @text, 0)
            ON CONFLICT(target_kind, target_id) DO UPDATE SET display_name = excluded.display_name
            """,
            new { kind = KindText(kind), id, text }, transaction);
        Prune(connection, transaction, kind, id);
        transaction.Commit();
    }

    public void SetHidden(TargetKind kind, int id, bool hidden) => SetHidden(kind, [id], hidden);

    /// <summary>
    /// All of them or none. Showing a title, a season or an episode also shows the files below it that were hidden
    /// one by one (a file that left a hidden placeholder title carries such a hide), so the item comes back in sight.
    /// </summary>
    public void SetHidden(TargetKind kind, IReadOnlyCollection<int> ids, bool hidden)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        foreach (var id in ids)
        {
            connection.Execute(
                """
                INSERT INTO overrides(target_kind, target_id, display_name, hidden) VALUES (@kind, @id, NULL, @hidden)
                ON CONFLICT(target_kind, target_id) DO UPDATE SET hidden = excluded.hidden
                """,
                new { kind = KindText(kind), id, hidden = hidden ? 1 : 0 }, transaction);
            Prune(connection, transaction, kind, id);
            if (!hidden) ShowFilesBelow(connection, transaction, kind, id);
        }

        transaction.Commit();
    }

    private static void ShowFilesBelow(SqliteConnection connection, SqliteTransaction transaction, TargetKind kind, int id)
    {
        var (titleId, season) = kind == TargetKind.Season ? LibraryIds.SplitSeason(id) : (0, 0);
        var files = kind switch
        {
            TargetKind.Title => "SELECT file_id FROM file_titles WHERE title_id = @id",
            TargetKind.Episode => "SELECT file_id FROM file_episodes WHERE episode_id = @id",
            TargetKind.Season =>
                "SELECT fe.file_id FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE e.title_id = @titleId AND e.season = @season",
            _ => null,
        };
        if (files is null) return;

        var args = new { id, titleId, season };
        connection.Execute(
            $"UPDATE overrides SET hidden = 0 WHERE target_kind = 'file' AND hidden = 1 AND target_id IN ({files})", args, transaction);
        connection.Execute(
            "DELETE FROM overrides WHERE target_kind = 'file' AND display_name IS NULL AND hidden = 0 AND poster_path IS NULL " +
            $"AND target_id IN ({files})",
            args, transaction);
    }

    /// <summary>Sets the poster of a title. Null goes back to TMDB's.</summary>
    /// <returns>The poster the title had chosen before, or null when it had none.</returns>
    public string? SetPoster(int titleId, string? posterPath)
    {
        using var connection = db.Open();
        // Not deferred: the old path is read and replaced under one write lock.
        using var transaction = connection.BeginTransaction(deferred: false);
        var kind = KindText(TargetKind.Title);
        var previous = connection.ExecuteScalar<string?>(
            "SELECT poster_path FROM overrides WHERE target_kind = @kind AND target_id = @titleId",
            new { kind, titleId }, transaction);
        connection.Execute(
            """
            INSERT INTO overrides(target_kind, target_id, display_name, hidden, poster_path) VALUES (@kind, @titleId, NULL, 0, @posterPath)
            ON CONFLICT(target_kind, target_id) DO UPDATE SET poster_path = excluded.poster_path
            """,
            new { kind, titleId, posterPath }, transaction);
        Prune(connection, transaction, TargetKind.Title, titleId);
        transaction.Commit();
        return previous;
    }

    /// <summary>An override with no name, no poster and no hidden flag says nothing, so its row goes.</summary>
    private static void Prune(SqliteConnection connection, SqliteTransaction transaction, TargetKind kind, int id) =>
        connection.Execute(
            "DELETE FROM overrides WHERE target_kind = @kind AND target_id = @id " +
            "AND display_name IS NULL AND hidden = 0 AND poster_path IS NULL",
            new { kind = KindText(kind), id }, transaction);

    private static string KindText(TargetKind kind) => kind.ToString().ToLowerInvariant();

    private static TargetKind ParseKind(string text) => Enum.Parse<TargetKind>(text, ignoreCase: true);

    private sealed class Row
    {
        public string Kind { get; set; } = "";
        public long TargetId { get; set; }
        public string? DisplayName { get; set; }
        public long Hidden { get; set; }
        public string? PosterPath { get; set; }
    }
}
