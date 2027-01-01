using System.Globalization;
using System.Text.RegularExpressions;

namespace ReelCabin.Core.Library;

/// <summary>Which copy stands for an episode that has several, such as a 1080p and a 4K one.</summary>
internal static partial class EpisodeCopies
{
    /// <summary>
    /// A copy on disk, then the one played last, where a quick look (<see cref="FileEntry.IsGlance"/>) is no play, then the
    /// one most like <paramref name="like"/>. Null without copies.
    /// </summary>
    public static FileEntry? Preferred(IEnumerable<FileEntry> copies, FileEntry? like) =>
        Pick(copies, like, f => f.WasPlayed && !f.IsGlance ? f.Progress!.LastPlayed : DateTime.MinValue);

    /// <summary>A copy on disk, then the one most like <paramref name="like"/>, whatever was played. Null without copies.</summary>
    public static FileEntry? MostLike(IEnumerable<FileEntry> copies, FileEntry like) => Pick(copies, like, _ => DateTime.MinValue);

    private static FileEntry? Pick(IEnumerable<FileEntry> copies, FileEntry? like, Func<FileEntry, DateTime> playedAt)
    {
        var all = copies.ToList();
        if (all.Count < 2) return all.FirstOrDefault();

        var model = like is null ? null : new Release(like);
        return all.OrderBy(f => f.Missing).ThenByDescending(playedAt)
            .ThenByDescending(f => model is null ? default : new Release(f).LikenessTo(model))
            .ThenBy(f => f.RelPath, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Id)
            .First();
    }

    /// <summary>What tells one release of a show from another: where its files are and how they are named.</summary>
    private sealed class Release
    {
        private readonly int _folderId;
        private readonly string[] _folders;
        private readonly int? _resolution;
        private readonly HashSet<string> _words;

        public Release(FileEntry file)
        {
            _folderId = file.FolderId;
            _folders = file.RelPath.Split('\\', '/')[..^1];
            _resolution = ResolutionOf(file.RelPath);
            _words = Word().Matches(Path.ChangeExtension(file.RelPath, null)).Select(m => m.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }

        /// <summary>Compares part by part, the most telling first. The greater, the more alike.</summary>
        public (bool SameLibraryFolder, int FoldersInCommon, bool SameResolution, int WordsInCommon, int MinusOtherWords) LikenessTo(Release other)
        {
            var common = _words.Count(other._words.Contains);
            return (
                _folderId == other._folderId,
                _folderId == other._folderId ? _folders.Zip(other._folders).TakeWhile(p => string.Equals(p.First, p.Second, StringComparison.OrdinalIgnoreCase)).Count() : 0,
                _resolution == other._resolution,
                common,
                common - _words.Count);
        }

        // "1080p" says it outright. "UHD" can also name the disc a 1080p file was made from, so it counts only without one.
        private static int? ResolutionOf(string path) =>
            Lines().Matches(path) is { Count: > 0 } lines ? int.Parse(lines[^1].Groups["n"].ValueSpan, CultureInfo.InvariantCulture)
            : UltraHd().IsMatch(path) ? 2160
            : null;
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?<n>[0-9]{3,4})[pi](?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Lines();

    [GeneratedRegex(@"(?<![\p{L}\p{N}])(?:4k|uhd)(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UltraHd();

    [GeneratedRegex(@"[\p{L}\p{N}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Word();
}
