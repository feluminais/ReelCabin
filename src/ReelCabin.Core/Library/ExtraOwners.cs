namespace ReelCabin.Core.Library;

/// <summary>An extra a scan set aside, and where it is.</summary>
internal readonly record struct SetAsideFile(int Id, int FolderId, string RelPath);

/// <summary>
/// Which title each extra goes with: the one title that has files in the nearest folder above it with any. Where that
/// folder has several, such as one of loose films, the film whose file name the extra's name starts with.
/// </summary>
internal static class ExtraOwners
{
    public static ILookup<int, ExtraVideo> Find(IReadOnlyList<SetAsideFile> extras, IReadOnlyList<FileEntry> files)
    {

        var libraryFolders = extras.Select(e => e.FolderId).ToHashSet();
        var byFolder = new Dictionary<(int, string), List<FileEntry>>(new FolderComparer());
        foreach (var file in files)
        {
            if (file.TitleId is null || !libraryFolders.Contains(file.FolderId)) continue;
            foreach (var folder in FoldersAbove(file.RelPath))
            {
                if (!byFolder.TryGetValue((file.FolderId, folder), out var held)) byFolder[(file.FolderId, folder)] = held = [];
                held.Add(file);
            }
        }

        return extras.OrderBy(e => e.RelPath, StringComparer.OrdinalIgnoreCase)
            .Select(extra => (Extra: extra, TitleId: TitleOf(extra, byFolder)))
            .Where(p => p.TitleId is not null)
            .ToLookup(p => p.TitleId!.Value, p => new ExtraVideo(p.Extra.Id, Path.GetFileNameWithoutExtension(p.Extra.RelPath), p.Extra.RelPath));
    }

    private static int? TitleOf(SetAsideFile extra, Dictionary<(int, string), List<FileEntry>> byFolder)
    {
        var near = FoldersAbove(extra.RelPath).Select(f => byFolder.GetValueOrDefault((extra.FolderId, f))).FirstOrDefault(f => f is not null);
        if (near is null) return null;

        var titles = near.Select(f => f.TitleId!.Value).Distinct().Take(2).ToList();
        if (titles.Count == 1) return titles[0];

        var name = Path.GetFileNameWithoutExtension(extra.RelPath);
        return near.Where(f => StartsWithName(name, f.Name)).MaxBy(f => f.Name.Length)?.TitleId;
    }

    // "Up-trailer" starts with "Up". "Upgrade-trailer" doesn't.
    private static bool StartsWithName(string name, string film) =>
        name.StartsWith(film, StringComparison.OrdinalIgnoreCase) && (name.Length == film.Length || !char.IsLetterOrDigit(name[film.Length]));

    /// <summary>The file's folder, then each one above it, up to the library folder itself ("").</summary>
    private static IEnumerable<string> FoldersAbove(string relPath)
    {
        for (var folder = Path.GetDirectoryName(relPath); !string.IsNullOrEmpty(folder); folder = Path.GetDirectoryName(folder))
            yield return folder;
        yield return "";
    }

    private sealed class FolderComparer : IEqualityComparer<(int Id, string Path)>
    {
        public bool Equals((int Id, string Path) x, (int Id, string Path) y) =>
            x.Id == y.Id && string.Equals(x.Path, y.Path, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((int Id, string Path) key) => HashCode.Combine(key.Id, StringComparer.OrdinalIgnoreCase.GetHashCode(key.Path));
    }
}
