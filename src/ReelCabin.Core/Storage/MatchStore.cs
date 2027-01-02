using System.Text.Json;
using Dapper;
using ReelCabin.Core.Identification;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using Microsoft.Data.Sqlite;

namespace ReelCabin.Core.Storage;

/// <summary>A show folder and parsed title whose episodes belong to one title.</summary>
public sealed record MatchRule(int FolderId, string ShowFolder, string ParsedTitle);

/// <summary>A file's match as stored: its title, how it was made, and its episode links (ids, ascending).</summary>
public sealed record CurrentMatch(int TitleId, string Source, double Confidence, string Status, IReadOnlyList<int> EpisodeIds, int? Part);

/// <summary>A confirmed correction: the file's new title and episodes, and the match the viewer saw before it.</summary>
public sealed record RepairWrite(int FileId, CurrentMatch Seen, int TitleId, IReadOnlyList<int> EpisodeIds, int? Part);

/// <summary>
/// Which title and episodes each file is, the review candidates for files nobody could place, and the
/// match rules. Every method that changes a file runs in one transaction.
/// <para>
/// A match also settles what a missing file left behind: when the matched file is the same movie, or the same
/// episodes of the same show, as a row whose file is gone from a folder that can be read, it is a new copy of that
/// file. It takes over the row's progress, hand match and file-level edits, and the row is deleted, in the
/// transaction of the match. A row whose folder can't be reached is never touched: its drive may only be unplugged.
/// </para>
/// <para>
/// A file that was not on an archived title before brings that title back to the library (<see cref="TitleReturned"/>),
/// once it is matched: one that waits in Needs review doesn't.
/// </para>
/// </summary>
public sealed class MatchStore(LibraryDatabase db, TimeProvider? timeProvider = null)
{
    private const int ReviewCandidateCount = 5;
    private const double RankScoreStep = 0.1;
    private const string UserSource = "user";

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;

    private string Now() => FileStore.FormatTime(_time.GetUtcNow());

    /// <summary>Raised with a title that identification took out of the Archive, once the change is stored.</summary>
    public event Action<int>? TitleReturned;

    /// <summary>
    /// Points the file at the title and episodes and marks it matched. Earlier links, provisional ones
    /// included, and its review candidates are replaced. A source other than "user" never replaces the
    /// user's own match, nor a file the user marked "not a movie or show": the write is skipped and false is returned.
    /// </summary>
    /// <param name="part">The file is this part of its one episode. Null when it holds its episodes whole.</param>
    public bool SetMatch(int fileId, int titleId, IReadOnlyList<int> episodeIds, double confidence, string source, int? part = null) =>
        SetMatch(fileId, titleId, episodeIds, confidence, source, out _, part);

    /// <param name="replaced">How many missing files this one took the place of (see the class remarks).</param>
    public bool SetMatch(
        int fileId, int titleId, IReadOnlyList<int> episodeIds, double confidence, string source, out int replaced, int? part = null)
    {
        replaced = 0;
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        if (source != UserSource && UserDecided(connection, transaction, fileId)) return false;

        var written = WriteMatch(connection, transaction, fileId, titleId, episodeIds, part, confidence, source);
        replaced = written.Replaced;
        transaction.Commit();
        if (written.Returned) TitleReturned?.Invoke(titleId);
        return true;
    }

    /// <summary>
    /// The user's own choice for one file, in one transaction: the match, the rule for its show folder and
    /// parsed title (when given), and the other files that rule covers and that wait in "review" or "offline"
    /// (episodes of that folder and show with no user match of their own), set back to "pending" so the next
    /// identification run applies the rule to them. Returns how many files were set back.
    /// A placeholder title the file was the last one of hands the title its name and chosen poster, where the title
    /// has none of its own: the placeholder goes once it has no files.
    /// </summary>
    public int SetUserMatch(int fileId, int titleId, IReadOnlyList<int> episodeIds, MatchRule? rule, int? part = null)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        var written = WriteMatch(connection, transaction, fileId, titleId, episodeIds, part, 1.0, UserSource);
        if (written.Placeholder is { } placeholder && placeholder != titleId && !HasFiles(connection, transaction, placeholder))
            CarryEdits(connection, transaction, placeholder, titleId);
        if (rule is null)
        {
            transaction.Commit();
            return 0;
        }

        var key = TitleNormalizer.Normalize(rule.ParsedTitle);
        StoreRule(connection, transaction, rule.FolderId, rule.ShowFolder, key, titleId);

        var requeued = 0;
        var waiting = connection.Query<WaitingRow>(
            """
            SELECT id, parsed_json AS ParsedJson FROM files
            WHERE folder_id = @FolderId AND id <> @fileId AND status IN ('review', 'offline')
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE file_id = files.id AND source = 'user')
            """,
            new { rule.FolderId, fileId }, transaction).ToList();
        foreach (var row in waiting)
        {
            var parsed = ParsedJson.Deserialize(row.ParsedJson);
            if (parsed.Kind != MediaKind.Episode || parsed.ShowFolder != rule.ShowFolder
                || TitleNormalizer.Normalize(parsed.Title) != key) continue;

            SetStatus(connection, transaction, (int)row.Id, "pending");
            requeued++;
        }

        transaction.Commit();
        return requeued;
    }

    /// <summary>
    /// The user's choice to leave a file without a match: it stays on its current title, as a match made by hand, so
    /// no identification touches it. Only include confirmed review files on this same title.
    /// </summary>
    public IReadOnlyList<int> KeepReviewTitle(int fileId, IReadOnlyCollection<int>? include, string? separateName)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        if (connection.ExecuteScalar<int?>("SELECT title_id FROM file_titles WHERE file_id = @fileId",
                new { fileId }, transaction) is not { } current) return [];

        var files = connection.Query<long>(
                """
                SELECT f.id FROM files f
                JOIN file_titles ft ON ft.file_id = f.id
                JOIN titles t ON t.id = ft.title_id
                WHERE ft.title_id = @current AND f.status = 'review' AND f.missing = 0
                  AND (f.id = @fileId OR (t.kind = 'show' AND f.id IN @include))
                ORDER BY f.id
                """,
                new { current, fileId, include = include ?? [] }, transaction)
            .Select(id => (int)id).ToList();
        if (!files.Contains(fileId)) return [];
        if (separateName is not null)
        {
            var separate = connection.ExecuteScalar<int>(
                "INSERT INTO titles(kind, name) VALUES ('show', @separateName) RETURNING id", new { separateName }, transaction);
            WriteMatch(connection, transaction, fileId, separate, [], null, 1, UserSource);
            transaction.Commit();
            return [fileId];
        }

        BringBackReviewed(connection, transaction, files, current);
        connection.Execute("UPDATE file_titles SET source = 'user', confidence = 1.0 WHERE file_id IN @files", new { files }, transaction);
        connection.Execute("DELETE FROM review_candidates WHERE file_id IN @files", new { files }, transaction);
        connection.Execute("UPDATE files SET status = 'matched' WHERE id IN @files", new { files }, transaction);

        transaction.Commit();
        return files;
    }

    /// <summary>
    /// Takes back the user's picks for a title, in one transaction. Its files' links become automatic ones, which
    /// identification may replace, and the files are set to "pending". The rules that point at the title, and those
    /// that cover its files, are dropped. Returns the files set back.
    /// </summary>
    public IReadOnlyList<int> ForgetMatches(int titleId)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        var files = connection.Query<TitleFileRow>(
            """
            SELECT f.id, f.folder_id AS FolderId, f.parsed_json AS ParsedJson
            FROM files f JOIN file_titles ft ON ft.file_id = f.id
            WHERE ft.title_id = @titleId AND f.status <> 'not_media'
            """,
            new { titleId }, transaction).ToList();

        connection.Execute("DELETE FROM match_rules WHERE title_id = @titleId", new { titleId }, transaction);
        foreach (var file in files) Forget(connection, transaction, file);

        transaction.Commit();
        return files.Select(f => (int)f.Id).ToList();
    }

    /// <summary>
    /// <see cref="ForgetMatches"/> for these files alone, such as those one folder match stored: the user's picks among
    /// them become automatic links, the files are set to "pending", and the rules that cover them are dropped. A file
    /// that is no longer the user's pick is left as it is. Returns the files set back.
    /// </summary>
    public IReadOnlyList<int> ForgetFileMatches(IReadOnlyCollection<int> fileIds)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        var files = connection.Query<TitleFileRow>(
            """
            SELECT f.id, f.folder_id AS FolderId, f.parsed_json AS ParsedJson
            FROM files f JOIN file_titles ft ON ft.file_id = f.id
            WHERE f.id IN @fileIds AND ft.source = 'user' AND f.status <> 'not_media'
            """,
            new { fileIds }, transaction).ToList();
        foreach (var file in files) Forget(connection, transaction, file);

        transaction.Commit();
        return files.Select(f => (int)f.Id).ToList();
    }

    private static void Forget(SqliteConnection connection, SqliteTransaction transaction, TitleFileRow file)
    {
        var parsed = ParsedJson.Deserialize(file.ParsedJson);
        connection.Execute(
            "DELETE FROM match_rules WHERE folder_id = @FolderId AND show_folder = @showFolder AND parsed_title = @key",
            new { file.FolderId, showFolder = parsed.ShowFolder ?? "", key = TitleNormalizer.Normalize(parsed.Title) },
            transaction);
        connection.Execute("UPDATE file_titles SET source = 'auto' WHERE file_id = @Id", new { file.Id }, transaction);
        SetStatus(connection, transaction, (int)file.Id, "pending");
    }

    /// <summary>
    /// The show a file lies among the episodes of: the nearest folder, from the file's own up to the library
    /// folder, that holds matched episodes, when all of them are of one show. Null when that folder mixes shows, or
    /// no folder on the way holds an episode.
    /// </summary>
    public int? ShowAround(int folderId, string relPath)
    {
        using var connection = db.Open();
        var separator = relPath.Contains('/', StringComparison.Ordinal) ? '/' : '\\';
        var dir = relPath;
        do
        {
            var cut = dir.LastIndexOf(separator);
            dir = cut < 0 ? "" : dir[..cut];
            var shows = connection.Query<long>(
                """
                SELECT DISTINCT ft.title_id FROM files f
                JOIN file_titles ft ON ft.file_id = f.id
                JOIN titles t ON t.id = ft.title_id AND t.kind = 'show' AND t.tmdb_id IS NOT NULL
                WHERE f.folder_id = @folderId AND f.status = 'matched'
                  AND substr(f.rel_path, 1, length(@prefix)) = @prefix COLLATE NOCASE
                  AND EXISTS (SELECT 1 FROM file_episodes fe WHERE fe.file_id = f.id)
                LIMIT 2
                """,
                new { folderId, prefix = dir.Length == 0 ? "" : dir + separator }).ToList();
            if (shows.Count > 0) return shows.Count == 1 ? (int)shows[0] : null;
        }
        while (dir.Length > 0);

        return null;
    }

    /// <summary>The show an episode belongs to. Null for an id no episode has.</summary>
    public int? TitleOfEpisode(int episodeId)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<int?>("SELECT title_id FROM episodes WHERE id = @episodeId", new { episodeId });
    }

    public int? TitleOf(int fileId)
    {
        using var connection = db.Open();
        var id = connection.ExecuteScalar<long?>(
            "SELECT title_id FROM file_titles WHERE file_id = @fileId LIMIT 1", new { fileId });
        return id is { } found ? (int)found : null;
    }

    /// <summary>
    /// Moves the rule of one show folder and parsed title to the show folder its files are in now, for the scanner,
    /// in the scan's transaction. A rule the new folder already has stays. The old rule goes unless a file that is
    /// still on disk in the old show folder reads as that title.
    /// </summary>
    /// <param name="parsedTitle">The parsed title, normalized or not.</param>
    internal static void MoveRule(
        SqliteConnection connection, SqliteTransaction transaction,
        int fromFolderId, string fromShowFolder, int toFolderId, string toShowFolder, string parsedTitle)
    {
        var key = TitleNormalizer.Normalize(parsedTitle);
        var moved = connection.Execute(
            """
            INSERT INTO match_rules(folder_id, show_folder, parsed_title, title_id)
            SELECT @toFolderId, @toShowFolder, parsed_title, title_id FROM match_rules
            WHERE folder_id = @fromFolderId AND show_folder = @fromShowFolder AND parsed_title = @key
            ON CONFLICT(folder_id, show_folder, parsed_title) DO NOTHING
            """,
            new { fromFolderId, fromShowFolder, toFolderId, toShowFolder, key }, transaction);
        if (moved == 0 && !RuleExists(connection, transaction, fromFolderId, fromShowFolder, key)) return;

        var stillThere = connection.Query<string>(
                "SELECT parsed_json FROM files WHERE folder_id = @fromFolderId AND missing = 0 AND status <> 'not_media'",
                new { fromFolderId }, transaction)
            .Select(TryParse)
            .Any(p => p is { Kind: MediaKind.Episode } && p.ShowFolder == fromShowFolder && TitleNormalizer.Normalize(p.Title) == key);
        if (stillThere) return;

        connection.Execute(
            "DELETE FROM match_rules WHERE folder_id = @fromFolderId AND show_folder = @fromShowFolder AND parsed_title = @key",
            new { fromFolderId, fromShowFolder, key }, transaction);
    }

    private static bool RuleExists(SqliteConnection connection, SqliteTransaction transaction, int folderId, string showFolder, string key) =>
        connection.ExecuteScalar<int>(
            "SELECT EXISTS (SELECT 1 FROM match_rules WHERE folder_id = @folderId AND show_folder = @showFolder AND parsed_title = @key)",
            new { folderId, showFolder, key }, transaction) != 0;

    private static ParsedMedia? TryParse(string json)
    {
        try
        {
            return ParsedJson.Deserialize(json);
        }
        catch (System.Text.Json.JsonException)
        {
            return null;
        }
    }

    /// <param name="Placeholder">The provisional title the file was on before, if any.</param>
    /// <param name="Replaced">How many missing files the file took the place of.</param>
    /// <param name="Returned">The title was archived and is back in the library.</param>
    private readonly record struct Written(int? Placeholder, int Replaced, bool Returned);

    private Written WriteMatch(
        SqliteConnection connection, SqliteTransaction transaction, int fileId, int titleId,
        IReadOnlyList<int> episodeIds, int? part, double confidence, string source)
    {
        var placeholder = PlaceholderOf(connection, transaction, fileId);
        var previous = TitlesOf(connection, transaction, fileId);
        ClearLinks(connection, transaction, fileId);
        LinkTitle(connection, transaction, fileId, titleId, confidence, source);
        var returned = FollowArchive(connection, transaction, fileId, placeholder, previous, titleId);
        KeepHidden(connection, transaction, fileId, placeholder, titleId);
        KeepCollection(connection, transaction, previous, titleId);
        foreach (var episodeId in episodeIds)
        {
            connection.Execute(
                "INSERT INTO file_episodes(file_id, episode_id, part) VALUES (@fileId, @episodeId, @part) ON CONFLICT DO NOTHING",
                new { fileId, episodeId, part }, transaction);
        }

        SetStatus(connection, transaction, fileId, "matched");
        var replaced = TakeOverMissing(connection, transaction, fileId, titleId);
        // After the takeover, so a finish copied from a missing row is marked on the new links.
        WatchHistory.FollowFile(connection, transaction, fileId, Now());
        LeaveArchive(connection, transaction, previous, titleId);
        return new Written(placeholder, replaced, returned);
    }

    /// <summary>
    /// The file takes the place of the missing rows it is a new copy of (see the class remarks): what was set on
    /// them by hand, and where each account left them, move to it where it has nothing of its own, and they are deleted.
    /// The episodes and titles they were watched for keep their marks (<see cref="WatchHistory"/>).
    /// </summary>
    /// <returns>How many rows were replaced.</returns>
    private static int TakeOverMissing(SqliteConnection connection, SqliteTransaction transaction, int fileId, int titleId)
    {
        // A title known only by a file name groups files that may have nothing else in common.
        var kind = connection.ExecuteScalar<string?>(
            "SELECT kind FROM titles WHERE id = @titleId AND tmdb_id IS NOT NULL", new { titleId }, transaction);
        if (kind is null) return 0;
        if (connection.ExecuteScalar<int>("SELECT missing FROM files WHERE id = @fileId", new { fileId }, transaction) != 0) return 0;

        var episodes = EpisodesOf(connection, transaction, fileId);
        // A show's file that no episode was found for could be any of them. A part stands in only for the same part.
        if (kind == "show" && episodes.Count == 0) return 0;

        var missing = connection.Query<MissingRow>(
            """
            SELECT f.id, f.rel_path AS RelPath, d.path AS FolderPath
            FROM files f JOIN file_titles ft ON ft.file_id = f.id JOIN folders d ON d.id = f.folder_id
            WHERE ft.title_id = @titleId AND f.id <> @fileId AND f.missing = 1 AND f.status <> 'not_media'
            ORDER BY f.id DESC
            """,
            new { titleId, fileId }, transaction).ToList();

        var replaced = 0;
        foreach (var old in missing)
        {
            if (!episodes.SetEquals(EpisodesOf(connection, transaction, (int)old.Id))) continue;
            if (!FilePresence.IsGone(old.FolderPath, old.RelPath)) continue;

            var args = new { fileId, oldId = old.Id };
            connection.Execute(
                """
                INSERT OR IGNORE INTO progress(user_id, file_id, position_s, duration_s, watched, last_played,
                                               updated_at, watched_at, duration_at, unwatched_at)
                SELECT user_id, @fileId, position_s, duration_s, watched, last_played,
                       updated_at, watched_at, duration_at, unwatched_at
                FROM progress WHERE file_id = @oldId
                """,
                args, transaction);
            connection.Execute(
                """
                UPDATE file_titles SET source = 'user', confidence = 1.0
                WHERE file_id = @fileId AND EXISTS (SELECT 1 FROM file_titles WHERE file_id = @oldId AND source = 'user')
                """,
                args, transaction);
            connection.Execute(
                """
                INSERT INTO file_overrides(file_id, display_name, hidden)
                SELECT @fileId, display_name, hidden FROM file_overrides WHERE file_id = @oldId
                ON CONFLICT(file_id) DO UPDATE SET
                    display_name = COALESCE(file_overrides.display_name, excluded.display_name),
                    hidden = MAX(file_overrides.hidden, excluded.hidden)
                """,
                args, transaction);
            // The time a person set for the credits fits the same video only, and another release has another size.
            connection.Execute(
                """
                INSERT INTO credits(file_id, own_s)
                SELECT @fileId, c.own_s FROM credits c JOIN files old ON old.id = c.file_id JOIN files new ON new.id = @fileId
                WHERE c.file_id = @oldId AND c.own_s IS NOT NULL AND old.size = new.size
                ON CONFLICT(file_id) DO UPDATE SET own_s = COALESCE(credits.own_s, excluded.own_s)
                """,
                args, transaction);
            connection.Execute("DELETE FROM files WHERE id = @oldId", args, transaction);
            replaced++;
        }

        return replaced;
    }

    /// <summary>
    /// A copy that was matched before one of these files went missing takes the file's place, the way a copy matched after
    /// it does: a file moved to another drive is copied first and deleted then.
    /// </summary>
    public void HandOver(IReadOnlyCollection<int> missingIds)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        var copies = connection.Query<(long FileId, long TitleId)>(
            """
            SELECT DISTINCT f.id, t.id
            FROM file_titles mine
            JOIN titles t ON t.id = mine.title_id AND t.tmdb_id IS NOT NULL
            JOIN file_titles other ON other.title_id = t.id
            JOIN files f ON f.id = other.file_id AND f.missing = 0
            WHERE mine.file_id IN (SELECT value FROM json_each(@missing))
              AND (t.kind = 'movie'
                   OR EXISTS (SELECT 1 FROM file_episodes a JOIN file_episodes b ON b.episode_id = a.episode_id
                              WHERE a.file_id = mine.file_id AND b.file_id = f.id))
            ORDER BY f.id
            """,
            new { missing = JsonSerializer.Serialize(missingIds) }, transaction).ToList();
        foreach (var (fileId, titleId) in copies) TakeOverMissing(connection, transaction, (int)fileId, (int)titleId);
        transaction.Commit();
    }

    private static HashSet<(long Episode, long? Part)> EpisodesOf(SqliteConnection connection, SqliteTransaction transaction, int fileId) =>
        connection.Query<(long, long?)>("SELECT episode_id, part FROM file_episodes WHERE file_id = @fileId", new { fileId }, transaction).ToHashSet();

    private sealed class MissingRow
    {
        public long Id { get; set; }
        public string RelPath { get; set; } = "";
        public string FolderPath { get; set; } = "";
    }

    private sealed class WaitingRow
    {
        public long Id { get; set; }
        public string ParsedJson { get; set; } = "";
    }

    private sealed class TitleFileRow
    {
        public long Id { get; set; }
        public long FolderId { get; set; }
        public string ParsedJson { get; set; } = "";
    }

    /// <summary>
    /// Gives a file TMDB could not place a provisional title (confidence 0) and the status "offline", so it
    /// stays playable and listed until the lookup can run again. Skipped (false) for a file with a user match or
    /// one marked "not a movie or show", and for a file queued again while still linked automatically to a TMDB
    /// title (after a parser update): it keeps that title and its episodes, and stays pending for the next run.
    /// </summary>
    public bool SetProvisional(int fileId, int provisionalTitleId)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        if (UserDecided(connection, transaction, fileId) || HasAutomaticTmdbLink(connection, transaction, fileId)) return false;

        var placeholder = PlaceholderOf(connection, transaction, fileId);
        var previous = TitlesOf(connection, transaction, fileId);
        ClearLinks(connection, transaction, fileId);
        LinkTitle(connection, transaction, fileId, provisionalTitleId, 0, "auto");
        var returned = FollowArchive(connection, transaction, fileId, placeholder, previous, provisionalTitleId);
        KeepHidden(connection, transaction, fileId, placeholder, provisionalTitleId);
        KeepCollection(connection, transaction, previous, provisionalTitleId);
        SetStatus(connection, transaction, fileId, "offline");
        WatchHistory.FollowFile(connection, transaction, fileId, Now());
        LeaveArchive(connection, transaction, previous, provisionalTitleId);
        transaction.Commit();
        if (returned) TitleReturned?.Invoke(provisionalTitleId);
        return true;
    }

    /// <summary>
    /// Stores the best five candidates (replacing earlier ones) and marks the file "review". The file keeps its
    /// known show or a provisional title until the user decides, and only Needs review lists it. The candidates arrive
    /// best first. The stored score is that rank (1.0 for the best, 0.1 less for each place after it).
    /// Skipped (false) for a file with a user match or one marked "not a movie or show".
    /// </summary>
    public bool SetReview(int fileId, IReadOnlyList<SearchCandidate> candidates, int? provisionalTitleId = null)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        if (UserDecided(connection, transaction, fileId)) return false;

        var placeholder = PlaceholderOf(connection, transaction, fileId);
        var previous = TitlesOf(connection, transaction, fileId);
        ClearLinks(connection, transaction, fileId);
        if (provisionalTitleId is { } titleId)
        {
            LinkTitle(connection, transaction, fileId, titleId, 0, "auto");
            FollowArchive(connection, transaction, fileId, placeholder, previous, titleId, waits: true);
        }

        KeepHidden(connection, transaction, fileId, placeholder, provisionalTitleId);
        if (provisionalTitleId is { } moved) KeepCollection(connection, transaction, previous, moved);

        var rank = 0;
        foreach (var c in candidates.Take(ReviewCandidateCount))
        {
            connection.Execute(
                """
                INSERT INTO review_candidates(file_id, tmdb_id, kind, name, year, score)
                VALUES (@fileId, @TmdbId, @kind, @Name, @Year, @score)
                ON CONFLICT(file_id, kind, tmdb_id) DO UPDATE SET name = excluded.name, year = excluded.year, score = excluded.score
                """,
                new { fileId, c.TmdbId, kind = TitleStore.KindText(c.Kind), c.Name, c.Year, score = 1.0 - RankScoreStep * rank++ },
                transaction);
        }

        SetStatus(connection, transaction, fileId, "review");
        WatchHistory.FollowFile(connection, transaction, fileId, Now());
        LeaveArchive(connection, transaction, previous, provisionalTitleId);
        transaction.Commit();
        return true;
    }

    /// <summary>
    /// The file is not a movie or show: its title, episode and candidate links go and the status becomes "not_media", which
    /// identification never touches. A match made by hand goes too.
    /// </summary>
    internal static void SetNotMedia(SqliteConnection connection, SqliteTransaction transaction, int fileId, string now)
    {
        var previous = TitlesOf(connection, transaction, fileId);
        ClearLinks(connection, transaction, fileId);
        SetStatus(connection, transaction, fileId, "not_media");
        WatchHistory.FollowFile(connection, transaction, fileId, now);
        LeaveArchive(connection, transaction, previous, null);
    }

    /// <summary>Gives the file a match it had before. Nothing happens when the title or one of the episodes is gone.</summary>
    internal void MatchAgain(SqliteConnection connection, SqliteTransaction transaction, int fileId, CurrentMatch match)
    {
        if (connection.ExecuteScalar<int>("SELECT COUNT(*) FROM titles WHERE id = @TitleId", new { match.TitleId }, transaction) == 0
            || connection.ExecuteScalar<int>("SELECT COUNT(*) FROM episodes WHERE id IN @EpisodeIds", new { match.EpisodeIds }, transaction)
                != match.EpisodeIds.Count) return;

        WriteMatch(connection, transaction, fileId, match.TitleId, match.EpisodeIds, match.Part, match.Confidence, match.Source);
    }

    public bool HasUserMatch(int fileId)
    {
        using var connection = db.Open();
        return connection.ExecuteScalar<int>(
            "SELECT EXISTS (SELECT 1 FROM file_titles WHERE file_id = @fileId AND source = 'user')", new { fileId }) != 0;
    }

    /// <summary>Puts a file the user matched back to "matched" after a rescan reset it. A file marked "not a movie or show" since stays so.</summary>
    public void RestoreMatched(int fileId)
    {
        using var connection = db.Open();
        connection.Execute("UPDATE files SET status = 'matched' WHERE id = @fileId AND status <> 'not_media'", new { fileId });
    }

    /// <summary>
    /// Remembers that files with this parsed title inside this show folder belong to the title. Titles are
    /// compared normalized, so "The.Show" and "the show" are one rule.
    /// </summary>
    public void AddRule(int folderId, string showFolder, string parsedTitle, int titleId)
    {
        using var connection = db.Open();
        StoreRule(connection, null, folderId, showFolder, TitleNormalizer.Normalize(parsedTitle), titleId);
    }

    private static void StoreRule(SqliteConnection connection, SqliteTransaction? transaction, int folderId, string showFolder, string key, int titleId) =>
        connection.Execute(
            """
            INSERT INTO match_rules(folder_id, show_folder, parsed_title, title_id)
            VALUES (@folderId, @showFolder, @key, @titleId)
            ON CONFLICT(folder_id, show_folder, parsed_title) DO UPDATE SET title_id = excluded.title_id
            """,
            new { folderId, showFolder, key, titleId }, transaction);

    public int? FindRule(int folderId, string showFolder, string parsedTitle)
    {
        using var connection = db.Open();
        var id = connection.ExecuteScalar<long?>(
            "SELECT title_id FROM match_rules WHERE folder_id = @folderId AND show_folder = @showFolder AND parsed_title = @key",
            new { folderId, showFolder, key = TitleNormalizer.Normalize(parsedTitle) });
        return id is { } found ? (int)found : null;
    }

    /// <summary>
    /// A placeholder (provisional) title the user renamed or chose a poster for is about to go: its files were
    /// identified. When every one of <paramref name="formerFileIds"/> now belongs to one title, that title takes the
    /// name and the poster, each where it has none of the user's own, and a show's own watched mark. Nothing happens
    /// while a file is still on the placeholder.
    /// </summary>
    /// <returns>True when a name, a poster or a watched mark was carried over.</returns>
    public bool CarryPlaceholderEdits(int placeholderId, IReadOnlyCollection<int> formerFileIds)
    {
        if (formerFileIds.Count == 0) return false;

        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        if (HasFiles(connection, transaction, placeholderId)) return false;

        var titles = connection.Query<long>(
            "SELECT DISTINCT title_id FROM file_titles WHERE file_id IN @formerFileIds", new { formerFileIds }, transaction).ToList();
        var linked = connection.ExecuteScalar<int>(
            "SELECT COUNT(DISTINCT file_id) FROM file_titles WHERE file_id IN @formerFileIds", new { formerFileIds }, transaction);
        if (titles.Count != 1 || linked != formerFileIds.Count) return false;

        var carried = CarryEdits(connection, transaction, placeholderId, (int)titles[0]);
        transaction.Commit();
        return carried;
    }

    private static bool HasFiles(SqliteConnection connection, SqliteTransaction transaction, int titleId) =>
        connection.ExecuteScalar<int>(
            "SELECT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @titleId)", new { titleId }, transaction) != 0;

    /// <summary>
    /// The name and the chosen poster of a placeholder go to the title its files went to, each only where that title
    /// has none. A poster that was carried leaves the placeholder's row, so one picture is never two titles' to delete.
    /// A show's own watched mark goes along too: no file carries it, and it would keep the empty placeholder.
    /// </summary>
    private static bool CarryEdits(SqliteConnection connection, SqliteTransaction transaction, int placeholderId, int titleId)
    {
        var marks = connection.Execute(
            """
            INSERT OR IGNORE INTO title_watched(user_id, title_id, watched_at, via_file_id)
            SELECT w.user_id, @titleId, w.watched_at, w.via_file_id
            FROM title_watched w JOIN titles p ON p.id = w.title_id
            WHERE w.title_id = @placeholderId AND p.kind = 'show';
            DELETE FROM title_watched WHERE title_id = @placeholderId AND (SELECT kind FROM titles WHERE id = @placeholderId) = 'show';
            """,
            new { placeholderId, titleId }, transaction);
        var from = connection.QuerySingleOrDefault<(string? Name, string? Poster)>(
            "SELECT display_name, poster_path FROM title_overrides WHERE title_id = @placeholderId",
            new { placeholderId }, transaction);
        if (from.Name is null && from.Poster is null) return marks > 0;

        var before = connection.QuerySingleOrDefault<(string? Name, string? Poster)>(
            "SELECT display_name, poster_path FROM title_overrides WHERE title_id = @titleId",
            new { titleId }, transaction);
        var name = before.Name is null ? from.Name : null;
        var poster = before.Poster is null ? from.Poster : null;
        if (name is null && poster is null) return marks > 0;

        connection.Execute(
            """
            INSERT INTO title_overrides(title_id, display_name, poster_path) VALUES (@titleId, @name, @poster)
            ON CONFLICT(title_id) DO UPDATE SET
                display_name = COALESCE(title_overrides.display_name, excluded.display_name),
                poster_path = COALESCE(title_overrides.poster_path, excluded.poster_path)
            """,
            new { titleId, name, poster }, transaction);
        if (poster is not null)
        {
            connection.Execute(
                "UPDATE title_overrides SET poster_path = NULL WHERE title_id = @placeholderId",
                new { placeholderId }, transaction);
        }

        return true;
    }

    /// <summary>The provisional title the file is on, if any.</summary>
    private static int? PlaceholderOf(SqliteConnection connection, SqliteTransaction transaction, int fileId) =>
        (int?)connection.ExecuteScalar<long?>(
            """
            SELECT ft.title_id FROM file_titles ft JOIN titles t ON t.id = ft.title_id
            WHERE ft.file_id = @fileId AND t.tmdb_id IS NULL LIMIT 1
            """,
            new { fileId }, transaction);

    /// <summary>
    /// A file leaving a placeholder title the user hid stays hidden: the title-level flag becomes a file-level one,
    /// since the placeholder goes once it has no files.
    /// </summary>
    private static void KeepHidden(SqliteConnection connection, SqliteTransaction transaction, int fileId, int? placeholder, int? newTitleId)
    {
        if (placeholder is not { } from || from == newTitleId) return;

        connection.Execute(
            """
            INSERT INTO file_overrides(file_id, hidden)
            SELECT @fileId, 1 WHERE EXISTS (SELECT 1 FROM title_overrides WHERE title_id = @from AND hidden = 1)
            ON CONFLICT(file_id) DO UPDATE SET hidden = 1
            """,
            new { fileId, from }, transaction);
    }

    /// <summary>The titles the file is on now.</summary>
    private static List<int> TitlesOf(SqliteConnection connection, SqliteTransaction transaction, int fileId) =>
        connection.Query<int>("SELECT title_id FROM file_titles WHERE file_id = @fileId", new { fileId }, transaction).ToList();

    /// <summary>A title the file was the last one of hands its place in a collection, and in the custom order, to the title the file moved to.</summary>
    private static void KeepCollection(SqliteConnection connection, SqliteTransaction transaction, List<int> previous, int newTitleId)
    {
        foreach (var from in previous.Where(id => id != newTitleId))
        {
            CollectionStore.Follow(connection, transaction, from, newTitleId);
            TitleOrderStore.Follow(connection, transaction, from, newTitleId);
        }
    }

    /// <summary>The file's title, how it was matched and its episode links, or null when it is linked to no title.</summary>
    public CurrentMatch? MatchOf(int fileId)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction();
        return MatchOf(connection, transaction, fileId);
    }

    internal static CurrentMatch? MatchOf(SqliteConnection connection, SqliteTransaction transaction, int fileId)
    {
        var link = connection.QuerySingleOrDefault<(long TitleId, string Source, double Confidence)?>(
            "SELECT title_id, source, confidence FROM file_titles WHERE file_id = @fileId ORDER BY title_id LIMIT 1",
            new { fileId }, transaction);
        if (link is not { } found) return null;

        var episodes = EpisodesOf(connection, transaction, fileId);
        var status = connection.ExecuteScalar<string>("SELECT status FROM files WHERE id = @fileId", new { fileId }, transaction) ?? "";
        return new CurrentMatch(
            (int)found.TitleId, found.Source, found.Confidence, status,
            [.. episodes.Select(e => (int)e.Episode).Order()], episodes.Select(e => (int?)e.Part).FirstOrDefault());
    }

    /// <summary>
    /// Writes confirmed episode corrections in one transaction. Each file is read again first: one whose title, source,
    /// episodes or status differ from what the viewer saw is left as it is and returned. A correction keeps the file's
    /// source and confidence, and a file that moves to another title becomes the viewer's own match. Watch marks
    /// follow the file (<see cref="WatchHistory.FollowFile"/>), and its progress stays with it.
    /// </summary>
    public IReadOnlyList<int> ApplyRepairs(IReadOnlyList<RepairWrite> writes)
    {
        using var connection = db.Open();
        using var transaction = BeginWrite(connection);
        var changed = new List<int>();
        foreach (var write in writes)
        {
            var now = MatchOf(connection, transaction, write.FileId);
            if (now is null || now.TitleId != write.Seen.TitleId || now.Source != write.Seen.Source || now.Status != "matched"
                || !now.EpisodeIds.SequenceEqual(write.Seen.EpisodeIds) || now.Part != write.Seen.Part)
            {
                changed.Add(write.FileId);
                continue;
            }

            var source = write.TitleId == now.TitleId ? now.Source : UserSource;
            var confidence = write.TitleId == now.TitleId ? now.Confidence : 1.0;
            WriteMatch(connection, transaction, write.FileId, write.TitleId, write.EpisodeIds, write.Part, confidence, source);
        }

        transaction.Commit();
        return changed;
    }

    /// <summary>Takes the write lock up front, so the user-link check and the write cannot be split by another writer.</summary>
    private static SqliteTransaction BeginWrite(SqliteConnection connection) => connection.BeginTransaction(deferred: false);

    private static bool HasUserLink(SqliteConnection connection, SqliteTransaction transaction, int fileId) =>
        connection.ExecuteScalar<int>(
            "SELECT EXISTS (SELECT 1 FROM file_titles WHERE file_id = @fileId AND source = 'user')",
            new { fileId }, transaction) != 0;

    /// <summary>
    /// The user matched the file or marked it "not a movie or show", possibly while an identification pass was
    /// working on an older read of it. Checked inside the write transaction, so the pass can't undo either.
    /// </summary>
    private static bool UserDecided(SqliteConnection connection, SqliteTransaction transaction, int fileId) =>
        HasUserLink(connection, transaction, fileId)
        || connection.ExecuteScalar<int>(
            "SELECT EXISTS (SELECT 1 FROM files WHERE id = @fileId AND status = 'not_media')", new { fileId }, transaction) != 0;

    private static bool HasAutomaticTmdbLink(SqliteConnection connection, SqliteTransaction transaction, int fileId) =>
        connection.ExecuteScalar<int>(
            """
            SELECT EXISTS (SELECT 1 FROM file_titles ft JOIN titles t ON t.id = ft.title_id
                           WHERE ft.file_id = @fileId AND ft.source IN ('auto', 'id_tag') AND t.tmdb_id IS NOT NULL)
            """,
            new { fileId }, transaction) != 0;

    private static void ClearLinks(SqliteConnection connection, SqliteTransaction transaction, int fileId)
    {
        connection.Execute("DELETE FROM file_titles WHERE file_id = @fileId", new { fileId }, transaction);
        connection.Execute("DELETE FROM file_episodes WHERE file_id = @fileId", new { fileId }, transaction);
        connection.Execute("DELETE FROM review_candidates WHERE file_id = @fileId", new { fileId }, transaction);
    }

    private static void LinkTitle(
        SqliteConnection connection, SqliteTransaction transaction, int fileId, int titleId, double confidence, string source) =>
        connection.Execute(
            "INSERT INTO file_titles(file_id, title_id, confidence, source) VALUES (@fileId, @titleId, @confidence, @source)",
            new { fileId, titleId, confidence, source }, transaction);

    /// <summary>
    /// Settles whether the title the file is on now is archived. One it was on before stays as it is, since identifying a
    /// file again is nothing new, unless the file only waited on it (<see cref="BringBackReviewed"/>). A title that has only
    /// files of an archived placeholder is archived with it, since the placeholder was only its name until it was known.
    /// For any other, the file is new and brings it back.
    /// </summary>
    /// <param name="waits">The file goes to Needs review, so it brings nothing back until it is reviewed.</param>
    /// <returns>True when the title was archived and is back in the library.</returns>
    private static bool FollowArchive(
        SqliteConnection connection, SqliteTransaction transaction, int fileId, int? placeholder, List<int> previous, int titleId, bool waits = false)
    {
        if (previous.Contains(titleId)) return !waits && BringBackReviewed(connection, transaction, [fileId], titleId);

        // A file that turned up after the placeholder was archived is not what was archived.
        var since = connection.ExecuteScalar<string?>(
            """
            SELECT archived_at FROM titles
            WHERE id = @placeholder AND archived_at >= (SELECT first_seen FROM files WHERE id = @fileId)
            """,
            new { placeholder, fileId }, transaction);
        if (since is null)
            return !waits && connection.Execute(
                "UPDATE titles SET archived_at = NULL WHERE id = @titleId AND archived_at IS NOT NULL", new { titleId }, transaction) > 0;

        connection.Execute(
            """
            UPDATE titles SET archived_at = @since
            WHERE id = @titleId AND archived_at IS NULL
              AND NOT EXISTS (SELECT 1 FROM file_titles WHERE title_id = @titleId AND file_id <> @fileId)
            """,
            new { since, titleId, fileId }, transaction);
        return false;
    }

    /// <summary>
    /// Takes the title out of the Archive when one of these files, which stay on it, is new to it: a file that waited in
    /// Needs review and turned up after the title was archived, or is all the title has.
    /// </summary>
    private static bool BringBackReviewed(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyCollection<int> fileIds, int titleId) =>
        connection.Execute(
            $"""
            UPDATE titles SET archived_at = NULL
            WHERE id = @titleId AND archived_at IS NOT NULL
              AND EXISTS (SELECT 1 FROM files n WHERE n.id IN @fileIds
                AND (n.first_seen > titles.archived_at OR (n.status = 'review' AND NOT {TitleStore.HasFile})))
            """,
            new { fileIds, titleId }, transaction) > 0;

    /// <summary>
    /// An archived title whose last file turned out to be something else leaves the Archive when that file was all there
    /// was to it. One with watch history, or saved, or in a collection stays.
    /// </summary>
    private static void LeaveArchive(SqliteConnection connection, SqliteTransaction transaction, List<int> previous, int? titleId) =>
        connection.Execute(
            $"UPDATE titles SET archived_at = NULL WHERE id IN @left AND archived_at IS NOT NULL AND {TitleStore.Unused}",
            new { left = previous.Where(id => id != titleId) }, transaction);

    private static void SetStatus(SqliteConnection connection, SqliteTransaction transaction, int fileId, string status) =>
        connection.Execute("UPDATE files SET status = @status WHERE id = @fileId", new { fileId, status }, transaction);
}
