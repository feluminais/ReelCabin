using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Windows.Management.Deployment;

namespace ReelCabin.Desktop;

/// <summary>
/// The logo a Microsoft Store app ships for lists and the taskbar (<c>Square44x44Logo</c> in its manifest), read from
/// the app's own files. The shell's picture of such an app has a coloured plate behind the logo. The file has none.
/// </summary>
internal static partial class StoreAppLogo
{
    /// <summary>The file to draw at <paramref name="pixels"/> for the app with this user model id. Null when none is found.</summary>
    public static string? PathFor(string appId, int pixels, bool lightTheme)
    {
        var bang = appId.IndexOf('!', StringComparison.Ordinal);
        if (bang <= 0) return null;

        try
        {
            var package = new PackageManager().FindPackagesForUser(string.Empty, appId[..bang]).FirstOrDefault();
            if (package?.InstalledLocation?.Path is not { Length: > 0 } root) return null;

            var manifest = XDocument.Load(Path.Combine(root, "AppxManifest.xml"));
            var logo = manifest.Descendants().Where(e => e.Name.LocalName == "Application")
                .Where(e => (string?)e.Attribute("Id") == appId[(bang + 1)..])
                .SelectMany(e => e.Elements().Where(v => v.Name.LocalName == "VisualElements"))
                .Select(v => (string?)v.Attribute("Square44x44Logo"))
                .FirstOrDefault(l => !string.IsNullOrWhiteSpace(l));
            if (logo is null) return null;

            var folder = Path.GetDirectoryName(Path.Combine(root, logo));
            if (folder is null || !Directory.Exists(folder)) return null;

            var name = Path.GetFileNameWithoutExtension(logo);
            var files = Directory.EnumerateFiles(folder, name + "*" + Path.GetExtension(logo)).Select(Path.GetFileName).OfType<string>();
            return Pick(files, name, pixels, lightTheme) is { } file ? Path.Combine(folder, file) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Xml.XmlException
                                      or System.Runtime.InteropServices.COMException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Among the variants of one logo ("AppList.targetsize-24_altform-unplated.png"), the one made for this size: an
    /// unplated one first (the theme's own, then the other theme's), then a plain one. Within a kind, the smallest
    /// that is at least <paramref name="pixels"/>, else the largest. The bare file ("AppList.png") and its scale
    /// variants come last.
    /// </summary>
    public static string? Pick(IEnumerable<string> files, string name, int pixels, bool lightTheme)
    {
        var sized = new List<(string File, int Size, int Kind)>();
        string? other = null;
        foreach (var file in files)
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (!stem.StartsWith(name, StringComparison.OrdinalIgnoreCase)) continue;

            var match = TargetSize().Match(stem[name.Length..]);
            if (!match.Success)
            {
                // "AppList.png" before "AppList.scale-200.png": names sort that way.
                if (other is null || string.CompareOrdinal(file, other) < 0) other = file;
                continue;
            }

            var altform = match.Groups["alt"].Value.ToLowerInvariant();
            var kind = altform switch
            {
                "unplated" => lightTheme ? 1 : 0,
                "lightunplated" => lightTheme ? 0 : 1,
                "" => 2,
                _ => -1, // a contrast variant and the like
            };
            if (kind >= 0) sized.Add((file, int.Parse(match.Groups["size"].Value, CultureInfo.InvariantCulture), kind));
        }

        return sized.GroupBy(s => s.Kind).OrderBy(kind => kind.Key)
                   .Select(kind => kind.Where(s => s.Size >= pixels).OrderBy(s => s.Size).Select(s => s.File).FirstOrDefault()
                                   ?? kind.OrderByDescending(s => s.Size).First().File)
                   .FirstOrDefault()
               ?? other;
    }

    [GeneratedRegex(@"^\.targetsize-(?<size>\d{1,4})(?:_altform-(?<alt>[a-z]+))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TargetSize();
}
