using System.Text.RegularExpressions;

namespace ReelCabin.Core.Parsing;

/// <summary>
/// Which videos of a library folder are trailers, featurettes and other extras, by where they are and how they are named.
/// A path alone only looks like an extra (<see cref="LooksLikeExtra"/>). To be one, except for a creditless opening or
/// ending, it needs the film or the episodes it goes with: a film called "Extras" has none beside it.
/// </summary>
public static partial class ExtraRules
{
    private static readonly HashSet<string> ExtraFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "trailers", "extras", "extra", "featurettes", "behind the scenes", "deleted scenes", "interviews",
    };

    /// <summary>The extras among <paramref name="relativePaths"/>, which are all the videos of one library folder.</summary>
    public static IReadOnlySet<string> Find(IReadOnlyCollection<string> relativePaths)
    {
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var suspects = new List<Place>();
        var foldersWithVideo = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in relativePaths)
        {
            var place = new Place(path);
            if (place.IsCreditless) found.Add(path);
            else if (place.LooksLikeExtra) suspects.Add(place);

            if (place.IsCreditless || place.HasExtraEnding) continue;

            // An episode in "Season 1" is the show folder's own video too.
            foldersWithVideo.Add(place.FolderAt(place.Folders.Length));
            if (place.Folders.Length > 0 && PathParser.IsSeasonFolder(place.Folders[^1]))
                foldersWithVideo.Add(place.FolderAt(place.Folders.Length - 1));
        }

        foreach (var place in suspects)
        {
            if (place.ExtraFolderDepths.Any(depth => foldersWithVideo.Contains(place.FolderAt(depth)))
                || (place.HasExtraEnding && foldersWithVideo.Contains(place.FolderAt(place.Folders.Length))))
            {
                found.Add(place.Path);
            }
        }

        return found;
    }

    /// <summary>The path has an extra's folder or name, whatever else is there.</summary>
    public static bool LooksLikeExtra(string relativePath) => new Place(relativePath).LooksLikeExtra;

    private sealed class Place
    {
        public Place(string path)
        {
            Path = path;
            var segments = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            var stem = segments.Length > 0 ? System.IO.Path.GetFileNameWithoutExtension(segments[^1]) : "";
            Folders = segments.Length > 0 ? segments[..^1] : [];
            IsCreditless = Creditless().IsMatch(stem);
            HasExtraEnding = ExtraEnding().IsMatch(stem);

            // In the library folder itself the folder has no film to go with.
            var depths = new List<int>();
            for (var depth = Folders.Length - 1; depth > 0 && !PathParser.IsSeasonFolder(Folders[depth]); depth--)
                if (ExtraFolders.Contains(Folders[depth]) && !IsShowNamed(Folders[depth], stem)) depths.Add(depth);
            ExtraFolderDepths = depths;
        }

        // "Extras\Season 1\...", which the loop stops at, and "Extras\Extras.S01E01.mkv" are the show "Extras".
        private static bool IsShowNamed(string folder, string stem) =>
            stem.StartsWith(folder, StringComparison.OrdinalIgnoreCase)
            && ReleaseNameParser.Parse(stem) is { Episodes.Count: > 0 } name
            && string.Equals(name.Title.Trim(' ', '-', '.', '_'), folder, StringComparison.OrdinalIgnoreCase);

        public string Path { get; }

        public string[] Folders { get; }

        public bool IsCreditless { get; }

        public bool HasExtraEnding { get; }

        public bool LooksLikeExtra => IsCreditless || HasExtraEnding || ExtraFolderDepths.Count > 0;

        /// <summary>How many folders lie above each folder that is named for extras.</summary>
        public IReadOnlyList<int> ExtraFolderDepths { get; }

        /// <summary>The path of the first <paramref name="depth"/> folders. Empty for the library folder itself.</summary>
        public string FolderAt(int depth) => string.Join('\\', Folders[..depth]);
    }

    // "Heat (1995)-trailer", "Heat.1995.trailer", "Heat-behindthescenes".
    [GeneratedRegex(@"(?:[-._]trailer|-(?:featurette|behindthescenes|deleted|deletedscene|interview))$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ExtraEnding();

    // The openings and endings without credits that anime releases come with: "NCOP", "NCED2", "NCOP01a", "NCED1v2".
    [GeneratedRegex(@"(?<![\p{L}\p{N}])NC(?:OP|ED)[0-9]{0,3}[a-z]?(?:v[0-9])?(?![\p{L}\p{N}])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Creditless();
}
