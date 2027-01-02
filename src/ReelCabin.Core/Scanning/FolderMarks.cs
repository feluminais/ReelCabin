using Dapper;
using Microsoft.Data.Sqlite;
using ReelCabin.Core.Library;
using ReelCabin.Core.Parsing;

namespace ReelCabin.Core.Scanning;

/// <summary>What set a file aside, as <c>files.extra</c> has it.</summary>
internal static class AsideBy
{
    public const long AddedBack = 0;
    public const long Extra = 1;
    public const long Folder = 2;
    public const long Camera = 3;
}

/// <summary>The marks that say which folders hold no movies and shows, and what they say about a file.</summary>
internal static class FolderMarks
{
    public static List<FolderMark> Read(SqliteConnection connection, SqliteTransaction? transaction = null, int? folderId = null) =>
        connection.Query<(long FolderId, string RelPath, string Contents)>(
                "SELECT folder_id, rel_path, contents FROM folder_contents WHERE @folderId IS NULL OR folder_id = @folderId ORDER BY folder_id, rel_path",
                new { folderId }, transaction)
            .Select(m => new FolderMark((int)m.FolderId, m.RelPath, Parse(m.Contents))).ToList();

    public static void Write(SqliteConnection connection, SqliteTransaction transaction, FolderMark mark) => connection.Execute(
        "INSERT INTO folder_contents(folder_id, rel_path, contents) VALUES (@FolderId, @RelPath, @contents)",
        new { mark.FolderId, mark.RelPath, contents = Format(mark.Contents) }, transaction);

    /// <summary>Takes the marks off a folder and the folders inside it.</summary>
    public static void Clear(SqliteConnection connection, SqliteTransaction transaction, int folderId, string relPath) => connection.Execute(
        """
        DELETE FROM folder_contents
        WHERE folder_id = @folderId
          AND (@relPath = '' OR rel_path = @relPath OR substr(rel_path, 1, length(@relPath) + 1) = @relPath || '\' COLLATE NOCASE)
        """,
        new { folderId, relPath }, transaction);

    /// <summary>The mark that counts for a path in the library folder these marks are of. Null where none does.</summary>
    public static FolderMark? For(IEnumerable<FolderMark> marks, string relPath) =>
        marks.Where(m => IsIn(relPath, m.RelPath)).MaxBy(m => m.RelPath.Length);

    public static bool IsIn(string relPath, string folder) =>
        folder.Length == 0
        || relPath.Length > folder.Length && relPath[folder.Length] == '\\' && relPath.StartsWith(folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>What a scan sets this file aside for, and whether the Other media page lists it. Null leaves it in the library.</summary>
    public static (long By, bool Other)? Judge(IReadOnlyList<FolderMark> marks, string relPath) => For(marks, relPath) switch
    {
        { Contents: FolderContents.Titles } => null,
        { } mark => (AsideBy.Folder, mark.Contents == FolderContents.Other),
        null => CameraNames.IsMatch(relPath) ? (AsideBy.Camera, true) : null,
    };

    private static string Format(FolderContents contents) => contents switch
    {
        FolderContents.Other => "other",
        FolderContents.Ignored => "ignored",
        _ => "titles",
    };

    private static FolderContents Parse(string text) => text switch
    {
        "other" => FolderContents.Other,
        "ignored" => FolderContents.Ignored,
        _ => FolderContents.Titles,
    };
}
