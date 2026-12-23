using Dapper;
using ReelCabin.Core.Library;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <param name="PosterPath">The poster chosen for a title. Null keeps TMDB's.</param>
public sealed record OverrideRow(TargetKind Kind, int TargetId, string? DisplayName, bool Hidden, string? PosterPath = null);

/// <summary>
/// The overrides layer: display names, hidden flags and chosen posters the user set over the scanned files. A target
/// is a title, season, episode, file or folder. Each kind has its own table, and an override goes with its target's
/// row. Setting one on an id that doesn't exist (its row went a moment ago) does nothing.
/// </summary>
public sealed class OverrideStore(LibraryDatabase db)
{
    public IReadOnlyList<OverrideRow> All()
    {
        using var connection = db.Open();
        return connection.Query<Row>(
                """
                SELECT 'Title' AS Kind, title_id AS Id, 0 AS Season, display_name AS DisplayName, hidden AS Hidden, poster_path AS PosterPath
                FROM title_overrides
                UNION ALL SELECT 'Season', title_id, season, display_name, hidden, NULL FROM season_overrides
                UNION ALL SELECT 'Episode', episode_id, 0, display_name, hidden, NULL FROM episode_overrides
                UNION ALL SELECT 'File', file_id, 0, display_name, hidden, NULL FROM file_overrides
                UNION ALL SELECT 'Folder', folder_id, 0, display_name, hidden, NULL FROM folder_overrides
                """)
            .Select(r => new OverrideRow(
                Enum.Parse<TargetKind>(r.Kind),
                r.Kind == nameof(TargetKind.Season) ? LibraryIds.Season((int)r.Id, (int)r.Season) : (int)r.Id,
                r.DisplayName, r.Hidden != 0, r.PosterPath))
            .ToList();
    }

    /// <summary>Sets the display name. Null or blank clears it.</summary>
    public void SetDisplayName(TargetKind kind, int id, string? name)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        Set(connection, transaction, kind, id, "display_name", string.IsNullOrWhiteSpace(name) ? null : name.Trim());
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
            Set(connection, transaction, kind, id, "hidden", hidden ? 1 : 0);
            if (!hidden) ShowFilesBelow(connection, transaction, kind, id);
        }

        transaction.Commit();
    }

    private static void ShowFilesBelow(SqliteConnection connection, SqliteTransaction transaction, TargetKind kind, int id)
    {
        var files = kind switch
        {
            TargetKind.Title => "SELECT file_id FROM file_titles WHERE title_id = @id",
            TargetKind.Episode => "SELECT file_id FROM file_episodes WHERE episode_id = @id",
            TargetKind.Season =>
                "SELECT fe.file_id FROM file_episodes fe JOIN episodes e ON e.id = fe.episode_id WHERE e.title_id = @id AND e.season = @season",
            _ => null,
        };
        if (files is null) return;

        var args = Arguments(kind, id);
        connection.Execute($"UPDATE file_overrides SET hidden = 0 WHERE hidden = 1 AND file_id IN ({files})", args, transaction);
        connection.Execute($"DELETE FROM file_overrides WHERE display_name IS NULL AND hidden = 0 AND file_id IN ({files})", args, transaction);
    }

    /// <summary>Sets the poster of a title. Null goes back to TMDB's.</summary>
    /// <returns>The poster the title had chosen before, or null when it had none.</returns>
    public string? SetPoster(int titleId, string? posterPath)
    {
        using var connection = db.Open();
        // Not deferred: the old path is read and replaced under one write lock.
        using var transaction = connection.BeginTransaction(deferred: false);
        var previous = connection.ExecuteScalar<string?>(
            "SELECT poster_path FROM title_overrides WHERE title_id = @titleId", new { titleId }, transaction);
        Set(connection, transaction, TargetKind.Title, titleId, "poster_path", posterPath);
        transaction.Commit();
        return previous;
    }

    /// <summary>
    /// Sets one column of a target's override. The row is made when there is none, and goes when it says nothing any
    /// more: no name, no poster and no hidden flag.
    /// </summary>
    private static void Set(SqliteConnection connection, SqliteTransaction transaction, TargetKind kind, int id, string column, object? value)
    {
        var (table, key, targets) = TableOf(kind);
        var isSeason = kind == TargetKind.Season;
        var args = Arguments(kind, id);
        args.Add("value", value);

        connection.Execute(
            $"""
             INSERT INTO {table}({key}{(isSeason ? ", season" : "")}, {column})
             SELECT id{(isSeason ? ", @season" : "")}, @value FROM {targets} WHERE id = @id
             ON CONFLICT DO UPDATE SET {column} = excluded.{column}
             """,
            args, transaction);
        connection.Execute(
            $"DELETE FROM {table} WHERE {key} = @id{(isSeason ? " AND season = @season" : "")} AND display_name IS NULL AND hidden = 0" +
            (kind == TargetKind.Title ? " AND poster_path IS NULL" : ""),
            args, transaction);
    }

    private static (string Table, string Key, string Targets) TableOf(TargetKind kind) => kind switch
    {
        TargetKind.Title => ("title_overrides", "title_id", "titles"),
        TargetKind.Season => ("season_overrides", "title_id", "titles"),
        TargetKind.Episode => ("episode_overrides", "episode_id", "episodes"),
        TargetKind.File => ("file_overrides", "file_id", "files"),
        TargetKind.Folder => ("folder_overrides", "folder_id", "folders"),
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    // A season's id holds its title's id and its number. In every other kind the id is the row's own.
    private static DynamicParameters Arguments(TargetKind kind, int id)
    {
        var args = new DynamicParameters();
        var (owner, season) = kind == TargetKind.Season ? LibraryIds.SplitSeason(id) : (id, 0);
        args.Add("id", owner);
        args.Add("season", season);
        return args;
    }

    private sealed class Row
    {
        public string Kind { get; set; } = "";
        public long Id { get; set; }
        public long Season { get; set; }
        public string? DisplayName { get; set; }
        public long Hidden { get; set; }
        public string? PosterPath { get; set; }
    }
}
