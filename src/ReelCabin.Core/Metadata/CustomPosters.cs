using System.Text.RegularExpressions;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Pictures from this PC chosen as posters, and the ones found beside or inside a title's files. A copy is kept in the
/// app's data, so the poster stays when the original moves. A copy is named like a TMDB image ("/customposter….png",
/// "/fileposter….png"), so the image cache, the sharing server and a viewer's PC handle it like any other poster. The
/// name is random, so nobody can ask for a picture they were not shown.
/// </summary>
/// <param name="directory">Where the copies are kept. It is made on the first save.</param>
public sealed partial class CustomPosters(string directory)
{
    private const string Prefix = "customposter";
    private const string FoundPrefix = "fileposter";

    /// <summary>Whether the poster path names a picture kept here rather than one of TMDB's.</summary>
    public static bool IsCustom(string posterPath) => NamePattern().IsMatch(posterPath);

    /// <summary>Whether the poster path names a picture found in a title's files (<see cref="SaveFound"/>).</summary>
    public static bool IsFound(string posterPath) => IsCustom(posterPath) && posterPath.StartsWith("/" + FoundPrefix, StringComparison.Ordinal);

    /// <summary>Keeps the picture (PNG) and returns the poster path that names it.</summary>
    public string Save(ReadOnlySpan<byte> png) => Save(Prefix, png);

    /// <summary>Keeps a picture (PNG) found in a title's files and returns the poster path that names it.</summary>
    public string SaveFound(ReadOnlySpan<byte> png) => Save(FoundPrefix, png);

    /// <summary>The poster paths of every picture kept by <see cref="SaveFound"/>.</summary>
    public IReadOnlyList<string> AllFound()
    {
        try
        {
            return Directory.Exists(directory)
                ? Directory.EnumerateFiles(directory, FoundPrefix + "*.png").Select(f => "/" + Path.GetFileName(f)).Where(IsFound).ToList()
                : [];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private string Save(string prefix, ReadOnlySpan<byte> png)
    {
        if (png.IsEmpty) throw new ArgumentException("There is no picture to keep.", nameof(png));

        var name = $"{prefix}{Guid.NewGuid():N}.png";
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(png);
        }

        // A crash before this line leaves only the temp file, never a half picture under the final name.
        File.Move(temp, path);
        return "/" + name;
    }

    /// <summary>The file for a poster path kept here, or null when it is none of ours or the file is gone.</summary>
    public string? PathOf(string posterPath)
    {
        if (!IsCustom(posterPath)) return null;

        var path = Path.Combine(directory, posterPath[1..]);
        return File.Exists(path) ? path : null;
    }

    /// <summary>Removes the copy. A file that can't be removed stays and costs only its space.</summary>
    public void Delete(string posterPath)
    {
        if (PathOf(posterPath) is not { } path) return;

        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    [GeneratedRegex(@"^/(?:customposter|fileposter)[0-9a-f]{32}\.png\z", RegexOptions.None, matchTimeoutMilliseconds: 1000)]
    private static partial Regex NamePattern();
}
