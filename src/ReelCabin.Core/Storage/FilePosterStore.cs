using Dapper;
using ReelCabin.Core.Metadata;
using ReelCabin.Core.Parsing;
using ReelCabin.Core.Probing;

namespace ReelCabin.Core.Storage;

/// <summary>A file of a title that has no poster, where <see cref="FilePosters"/> looks for one.</summary>
/// <param name="FolderPath">The library folder it is in.</param>
/// <param name="RelPath">Its path below the library folder, with backslashes.</param>
/// <param name="Tags">What its tags say. Null until ffprobe read them.</param>
public sealed record PosterlessFile(int FileId, int FolderId, string FolderPath, string RelPath, ParsedMedia Parsed, FileTags? Tags)
{
    public string FullPath => Path.Combine(FolderPath, RelPath);
}

/// <summary>
/// A title with no poster from TMDB or OMDb and none found in its files yet. One the owner chose covers it, but the
/// found one stays its default, shown again when the owner goes back to it.
/// </summary>
/// <param name="Files">Its files that are on disk, by path.</param>
public sealed record PosterlessTitle(int TitleId, TitleKind Kind, IReadOnlyList<PosterlessFile> Files);

/// <summary>The titles.file_poster column: the poster found beside or inside a title's files.</summary>
public sealed class FilePosterStore(LibraryDatabase db)
{
    /// <summary>The titles with no poster of their own and at least one file on disk in a folder that is switched on.</summary>
    public IReadOnlyList<PosterlessTitle> Posterless()
    {
        using var connection = db.Open();
        return connection.Query<Row>(
                """
                SELECT t.id AS TitleId, t.kind, f.id AS FileId, f.folder_id AS FolderId, d.path AS FolderPath,
                       f.rel_path AS RelPath, f.parsed_json AS ParsedJson, f.tags
                FROM titles t
                JOIN file_titles ft ON ft.title_id = t.id
                JOIN files f ON f.id = ft.file_id AND f.missing = 0
                JOIN folders d ON d.id = f.folder_id AND d.enabled = 1
                WHERE t.poster_path IS NULL AND t.file_poster IS NULL
                ORDER BY t.id, f.rel_path
                """)
            .GroupBy(r => (r.TitleId, r.Kind))
            .Select(g => new PosterlessTitle(
                (int)g.Key.TitleId,
                TitleStore.ParseKind(g.Key.Kind),
                g.Select(r => new PosterlessFile(
                    (int)r.FileId, (int)r.FolderId, r.FolderPath, r.RelPath, ParsedJson.Deserialize(r.ParsedJson), FileTagsJson.Deserialize(r.Tags)))
                    .ToList()))
            .ToList();
    }

    /// <summary>
    /// The title each file of a library folder belongs to, by path, with the title's kind. A file of no title (not a
    /// movie or show, or not identified yet) has none.
    /// </summary>
    public IReadOnlyList<(string RelPath, int? TitleId, TitleKind? Kind)> TitlesOfFolder(int folderId)
    {
        using var connection = db.Open();
        return connection.Query<(string RelPath, long? TitleId, string? Kind)>(
                """
                SELECT f.rel_path, t.id, t.kind
                FROM files f
                LEFT JOIN file_titles ft ON ft.file_id = f.id
                LEFT JOIN titles t ON t.id = ft.title_id
                WHERE f.folder_id = @folderId AND f.missing = 0
                """,
                new { folderId })
            .Select(r => (r.RelPath, (int?)r.TitleId, r.Kind is null ? (TitleKind?)null : TitleStore.ParseKind(r.Kind)))
            .ToList();
    }

    public void Set(int titleId, string posterPath)
    {
        using var connection = db.Open();
        connection.Execute("UPDATE titles SET file_poster = @posterPath WHERE id = @titleId", new { titleId, posterPath });
    }

    /// <summary>Forgets the found posters of titles that have one from TMDB or OMDb now.</summary>
    /// <returns>How many titles had one.</returns>
    public int ForgetCovered()
    {
        using var connection = db.Open();
        return connection.Execute("UPDATE titles SET file_poster = NULL WHERE file_poster IS NOT NULL AND poster_path IS NOT NULL");
    }

    /// <summary>Every found poster a title still shows or keeps.</summary>
    public IReadOnlySet<string> InUse()
    {
        using var connection = db.Open();
        return connection.Query<string>("SELECT file_poster FROM titles WHERE file_poster IS NOT NULL").ToHashSet(StringComparer.Ordinal);
    }

    private sealed class Row
    {
        public long TitleId { get; set; }
        public string Kind { get; set; } = "";
        public long FileId { get; set; }
        public long FolderId { get; set; }
        public string FolderPath { get; set; } = "";
        public string RelPath { get; set; } = "";
        public string ParsedJson { get; set; } = "";
        public string? Tags { get; set; }
    }
}
