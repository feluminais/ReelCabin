using System.Globalization;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// OMDb's posters are Amazon image links. They are kept as a path shaped like TMDB's (<c>/omdb1&lt;id&gt;.jpg</c>), so the
/// image cache, the sharing API and a viewer's own cache take them as they take TMDB's. The digit after "omdb" is the
/// number of @ signs that end the image id in the link.
/// </summary>
public static class OmdbPosters
{
    private const string Host = "https://m.media-amazon.com/images/M/";
    private const string Prefix = "omdb";

    /// <summary>The poster path for an OMDb poster link, or null for a link that is not an Amazon image.</summary>
    public static string? FromUrl(string? url)
    {
        if (url is null || !url.StartsWith(Host, StringComparison.Ordinal)) return null;

        var rest = url[Host.Length..];
        var at = rest.IndexOf('@', StringComparison.Ordinal);
        if (at <= 0) return null;

        var id = rest[..at];
        var signs = rest[at..].TakeWhile(c => c == '@').Count();
        if (signs is < 1 or > 9 || !id.All(char.IsAsciiLetterOrDigit)) return null;

        return string.Create(CultureInfo.InvariantCulture, $"/{Prefix}{signs}{id}.jpg");
    }

    /// <summary>Where to download an OMDb poster file name at a width. Null for a file name that is not one.</summary>
    public static Uri? UrlOf(string fileName, int width)
    {
        if (!fileName.StartsWith(Prefix, StringComparison.Ordinal) || fileName.Length < Prefix.Length + 6) return null;
        if (!char.IsAsciiDigit(fileName[Prefix.Length]) || !fileName.EndsWith(".jpg", StringComparison.Ordinal)) return null;

        var signs = fileName[Prefix.Length] - '0';
        var id = fileName[(Prefix.Length + 1)..^4];
        if (signs < 1 || id.Length == 0 || !id.All(char.IsAsciiLetterOrDigit)) return null;

        return new Uri(string.Create(CultureInfo.InvariantCulture, $"{Host}{id}{new string('@', signs)}._V1_SX{width}.jpg"));
    }
}
