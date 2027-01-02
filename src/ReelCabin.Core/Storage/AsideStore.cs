using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Library;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Scanning;

namespace ReelCabin.Core.Storage;

/// <summary>Sets files and whole folders aside that are no movies or shows, and adds them back. Each call is one transaction.</summary>
internal sealed class AsideStore(LibraryDatabase db, MatchStore matches, TimeProvider time)
{
    private const string Select =
        """
        SELECT f.id, f.rel_path AS RelPath, f.status = 'not_media' AS IsAside, f.extra, f.other,
               f.status = 'matched' AS IsMatched, EXISTS (SELECT 1 FROM file_titles WHERE file_id = f.id AND source = 'user') AS IsPicked
        FROM files f
        """;

    public IReadOnlyList<FolderMark> Marks()
    {
        using var connection = db.Open();
        return FolderMarks.Read(connection);
    }

    /// <summary>
    /// Says what is in a folder, for the files there and those to come. What was said about folders inside it goes. Files
    /// matched by hand stay in the library.
    /// </summary>
    public AsideChange SetFolder(int folderId, string relPath, FolderContents contents)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var all = FolderMarks.Read(connection, transaction, folderId);
        var before = all.Where(m => Same(m.RelPath, relPath) || FolderMarks.IsIn(m.RelPath, relPath)).ToList();
        FolderMarks.Clear(connection, transaction, folderId, relPath);
        if ((FolderMarks.For(all.Except(before), relPath)?.Contents ?? FolderContents.Titles) != contents)
            FolderMarks.Write(connection, transaction, new FolderMark(folderId, relPath, contents));

        var rows = connection.Query<Row>($"{Select} WHERE f.folder_id = @folderId", new { folderId }, transaction).ToList();
        var inside = rows.Where(r => FolderMarks.IsIn(r.RelPath, relPath));
        var changing = contents == FolderContents.Titles
            // An extra stays one, and a file someone marked by itself keeps that mark.
            ? inside.Where(r => r.IsAside != 0 && r.Extra != AsideBy.Extra && (r.Extra is not null || r.Other != 0)).ToList()
            : inside.Where(r => r.IsAside != 0
                ? r.Extra != AsideBy.Folder || r.Other == 1 != (contents == FolderContents.Other)
                : r.IsPicked == 0).ToList();
        var files = Before(connection, transaction, changing);
        if (contents == FolderContents.Titles)
        {
            // A camera's name would set the file aside again with the next scan.
            foreach (var row in changing) PutBack(connection, transaction, row.Id, CameraNames.IsMatch(row.RelPath) ? AsideBy.AddedBack : null);
            ExtraFiles.SetAside(connection, transaction, folderId, rows.ConvertAll(r => r.RelPath), Now());
        }
        else
        {
            foreach (var row in changing) SetAside(connection, transaction, row, AsideBy.Folder, contents == FolderContents.Other);
            TitleStore.DeleteUnkeptProvisional(connection, transaction);
        }

        transaction.Commit();
        return new AsideChange(files) { Folder = (folderId, relPath), Marks = before };
    }

    /// <summary>Sets these files aside, also ones matched by hand.</summary>
    public AsideChange SetFiles(IReadOnlyCollection<int> fileIds, bool other)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var changing = Files(connection, transaction, fileIds)
            .Where(r => r.IsAside == 0 || r.Other == 1 != other || r.Extra == AsideBy.Extra).ToList();
        var before = Before(connection, transaction, changing);
        foreach (var row in changing) SetAside(connection, transaction, row, null, other);
        TitleStore.DeleteUnkeptProvisional(connection, transaction);
        transaction.Commit();
        return new AsideChange(before);
    }

    /// <summary>Sends files that were set aside to identification. No scan sets one aside again.</summary>
    public AsideChange AddBack(IReadOnlyCollection<int> fileIds)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var changing = Files(connection, transaction, fileIds).Where(r => r.IsAside != 0).ToList();
        var before = Before(connection, transaction, changing);
        foreach (var row in changing) PutBack(connection, transaction, row.Id, AsideBy.AddedBack);
        transaction.Commit();
        return new AsideChange(before);
    }

    /// <summary>
    /// Puts the marks and the files back to what they were. A matched file has its match again. One that waited for a
    /// match is identified again.
    /// </summary>
    public void Undo(AsideChange change)
    {
        using var connection = db.Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (change.Folder is { } folder)
        {
            FolderMarks.Clear(connection, transaction, folder.FolderId, folder.RelPath);
            foreach (var mark in change.Marks) FolderMarks.Write(connection, transaction, mark);
        }

        var now = Files(connection, transaction, [.. change.Files.Select(f => f.Id)]).ToDictionary(r => r.Id);
        foreach (var file in change.Files)
        {
            if (!now.TryGetValue(file.Id, out var row)) continue;

            if (file.IsAside) SetAside(connection, transaction, row, file.Extra, file.Other);
            else PutBack(connection, transaction, row.Id, file.Extra);
            if (file.Match is { } match) matches.MatchAgain(connection, transaction, file.Id, match);
        }

        TitleStore.DeleteUnkeptProvisional(connection, transaction);
        transaction.Commit();
    }

    /// <summary>The folders that hold all of these files, from the nearest up to the library folder.</summary>
    public IReadOnlyList<FolderAround> Around(IReadOnlyCollection<int> fileIds)
    {
        using var connection = db.Open();
        var places = fileIds.Distinct().Chunk(500).SelectMany(ids => connection.Query<Place>(
            "SELECT f.folder_id AS FolderId, d.path AS FolderPath, f.rel_path AS RelPath FROM files f JOIN folders d ON d.id = f.folder_id WHERE f.id IN @ids",
            new { ids })).ToList();
        if (places.DistinctBy(p => p.FolderId).Count() != 1) return [];

        var place = places[0];

        var folderId = (int)place.FolderId;
        var files = connection.Query<Row>($"{Select} WHERE f.folder_id = @folderId AND f.missing = 0", new { folderId })
            .Where(r => r.IsAside == 0 && r.IsPicked == 0).ToList();
        // Every file of the titles that have one here, so a title that keeps a file elsewhere is not named.
        var titles = connection.Query<TitleFile>(
                """
                SELECT t.id AS TitleId, COALESCE(o.display_name, t.name) AS Name, f.folder_id AS FolderId, f.rel_path AS RelPath, ft.source = 'user' AS IsPicked
                FROM file_titles ft
                JOIN files f ON f.id = ft.file_id
                JOIN titles t ON t.id = ft.title_id
                LEFT JOIN title_overrides o ON o.title_id = t.id
                WHERE f.status = 'matched' AND t.tmdb_id IS NOT NULL
                  AND t.id IN (SELECT ft2.title_id FROM file_titles ft2 JOIN files f2 ON f2.id = ft2.file_id WHERE f2.folder_id = @folderId)
                """,
                new { folderId })
            .GroupBy(t => t.TitleId).ToList();

        var around = new List<FolderAround>();
        for (var at = Path.GetDirectoryName(place.RelPath) ?? ""; ; at = Path.GetDirectoryName(at) ?? "")
        {
            if (!places.TrueForAll(p => FolderMarks.IsIn(p.RelPath, at))) continue;

            var leaving = titles.Where(t => t.All(f => f.FolderId == folderId && f.IsPicked == 0 && FolderMarks.IsIn(f.RelPath, at)))
                .Select(t => t.First().Name).Order(StringComparer.CurrentCultureIgnoreCase).ToList();
            around.Add(new FolderAround(
                folderId, at, at.Length == 0 ? place.FolderPath : Path.Combine(place.FolderPath, at), files.Count(f => FolderMarks.IsIn(f.RelPath, at)), leaving));
            if (at.Length == 0) return around;
        }
    }

    /// <summary>The files of the Other media page, in folders that are switched on. One that is missing is left out.</summary>
    public IReadOnlyList<OwnVideo> Others(int userId)
    {
        using var connection = db.Open();
        var marks = FolderMarks.Read(connection).ToLookup(m => m.FolderId);
        return connection.Query<OtherRow>(
                """
                SELECT f.id, f.folder_id AS FolderId, d.path AS FolderPath, f.rel_path AS RelPath, f.size, f.mtime,
                       COALESCE(f.duration_s, NULLIF(p.duration_s, 0)) AS LengthS, p.position_s AS PositionS, p.watched, p.last_played AS LastPlayed
                FROM files f
                JOIN folders d ON d.id = f.folder_id
                LEFT JOIN progress p ON p.file_id = f.id AND p.user_id = @userId
                WHERE f.status = 'not_media' AND f.other = 1 AND f.missing = 0 AND d.enabled = 1
                ORDER BY d.path COLLATE NOCASE, f.rel_path COLLATE NOCASE
                """,
                new { userId })
            .Select(r => new OwnVideo(
                (int)r.Id, (int)r.FolderId, r.RelPath, Path.Combine(r.FolderPath, r.RelPath), GroupFolder(r, marks[(int)r.FolderId]), r.Size,
                DateTimeOffset.FromUnixTimeMilliseconds(r.Mtime).UtcDateTime, r.LengthS, r.PositionS ?? 0, r.Watched is 1,
                r.LastPlayed is null ? null : FileStore.ParseTime(r.LastPlayed)))
            .ToList();
    }

    private static string? GroupFolder(OtherRow row, IEnumerable<FolderMark> marks)
    {
        var marked = FolderMarks.For(marks, row.RelPath)?.RelPath ?? "";
        var below = marked.Length == 0 ? row.RelPath : row.RelPath[(marked.Length + 1)..];
        var first = below.IndexOf('\\');
        var folder = first > 0 ? Path.Combine(marked, below[..first]) : marked;
        return folder.Length == 0 ? null : Path.Combine(row.FolderPath, folder);
    }

    private void SetAside(SqliteConnection connection, SqliteTransaction transaction, Row row, long? by, bool other)
    {
        if (row.IsAside == 0) MatchStore.SetNotMedia(connection, transaction, (int)row.Id, Now());
        connection.Execute("UPDATE files SET extra = @by, other = @other WHERE id = @Id", new { by, other, row.Id }, transaction);
    }

    private static void PutBack(SqliteConnection connection, SqliteTransaction transaction, long id, long? by) => connection.Execute(
        "UPDATE files SET status = 'pending', extra = @by, other = 0 WHERE id = @id AND status = 'not_media'", new { id, by }, transaction);

    // A list of thousands is more than a query takes as parameters.
    private static List<Row> Files(SqliteConnection connection, SqliteTransaction transaction, IReadOnlyCollection<int> fileIds) =>
        fileIds.Distinct().Chunk(500)
            .SelectMany(ids => connection.Query<Row>($"{Select} WHERE f.id IN @ids", new { ids }, transaction)).ToList();

    private static List<AsideChange.FileBefore> Before(SqliteConnection connection, SqliteTransaction transaction, List<Row> rows) =>
        rows.ConvertAll(r => new AsideChange.FileBefore((int)r.Id, r.IsAside != 0, r.Extra, r.Other != 0,
            r.IsMatched == 0 ? null : MatchStore.MatchOf(connection, transaction, (int)r.Id)));

    private static bool Same(string one, string other) => string.Equals(one, other, StringComparison.OrdinalIgnoreCase);

    private string Now() => FileStore.FormatTime(time.GetUtcNow());

    private sealed class Row
    {
        public long Id { get; set; }
        public string RelPath { get; set; } = "";
        public long IsAside { get; set; }
        public long? Extra { get; set; }
        public long Other { get; set; }
        public long IsMatched { get; set; }
        public long IsPicked { get; set; }
    }

    private sealed class Place
    {
        public long FolderId { get; set; }
        public string FolderPath { get; set; } = "";
        public string RelPath { get; set; } = "";
    }

    private sealed class TitleFile
    {
        public long TitleId { get; set; }
        public string Name { get; set; } = "";
        public long FolderId { get; set; }
        public string RelPath { get; set; } = "";
        public long IsPicked { get; set; }
    }

    private sealed class OtherRow
    {
        public long Id { get; set; }
        public long FolderId { get; set; }
        public string FolderPath { get; set; } = "";
        public string RelPath { get; set; } = "";
        public long Size { get; set; }
        public long Mtime { get; set; }
        public double? LengthS { get; set; }
        public double? PositionS { get; set; }
        public long? Watched { get; set; }
        public string? LastPlayed { get; set; }
    }
}
