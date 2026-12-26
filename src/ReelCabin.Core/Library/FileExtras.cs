using ReelCabin.Core.Remote;

namespace ReelCabin.Core.Library;

/// <summary>The subtitle and audio files that go with a video, found by name beside it.</summary>
public static class FileExtras
{
    private static readonly Dictionary<string, ExtraKind> Kinds = new(StringComparer.OrdinalIgnoreCase)
    {
        [".srt"] = ExtraKind.Subtitle,
        [".ass"] = ExtraKind.Subtitle,
        [".ssa"] = ExtraKind.Subtitle,
        [".vtt"] = ExtraKind.Subtitle,
        [".sub"] = ExtraKind.Subtitle,
        [".idx"] = ExtraKind.Subtitle,
        [".sup"] = ExtraKind.Subtitle,
        [".mka"] = ExtraKind.Audio,
        [".ac3"] = ExtraKind.Audio,
        [".eac3"] = ExtraKind.Audio,
        [".dts"] = ExtraKind.Audio,
        [".flac"] = ExtraKind.Audio,
        [".aac"] = ExtraKind.Audio,
        [".mp3"] = ExtraKind.Audio,
    };

    /// <summary>What a file with this name holds, or null when it is neither subtitles nor sound.</summary>
    public static ExtraKind? KindOf(string name) => Kinds.TryGetValue(Path.GetExtension(name), out var kind) ? kind : null;

    /// <summary>
    /// Files in the video's own folder named after it and a dot ("Heat.en.srt" for "Heat.mkv"), sorted by name. A file
    /// that is a link is left out: it could lead outside the library folder. A folder that can't be read has none.
    /// </summary>
    /// <param name="videoPath">The video's full path, already checked as one the caller may reach.</param>
    public static IReadOnlyList<(string Path, ExtraKind Kind)> Beside(string videoPath)
    {
        if (Path.GetDirectoryName(videoPath) is not { Length: > 0 } folder) return [];

        var stem = Path.GetFileNameWithoutExtension(videoPath) + ".";
        var links = new FolderLinks();
        try
        {
            return Directory.EnumerateFiles(folder)
                .Select(path => (Path: path, Name: Path.GetFileName(path)))
                .Where(file => file.Name.StartsWith(stem, StringComparison.OrdinalIgnoreCase) && Kinds.ContainsKey(Path.GetExtension(file.Name)))
                .Where(file => !links.IsThroughLink(folder, file.Name))
                .OrderBy(file => file.Name, StringComparer.Ordinal)
                .Select(file => (file.Path, Kinds[Path.GetExtension(file.Name)]))
                .ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
