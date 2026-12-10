using System.Globalization;

namespace ReelCabin.Core.Metadata;

/// <summary>
/// Pictures from this PC chosen for people, one per person id, shown instead of the source's photo wherever that person
/// is listed. They stay on this PC: nothing here is shared or sent anywhere. Each saved picture gets a new file name, so
/// an image cache keyed by path never shows the one it replaced.
/// </summary>
/// <param name="directory">Where they are kept. It is made on the first save.</param>
public sealed class PersonPictures(string directory)
{
    private const string Prefix = "person";

    /// <summary>Every person with a chosen picture, and its file.</summary>
    public IReadOnlyDictionary<int, string> All()
    {
        var all = new Dictionary<int, string>();
        if (!Directory.Exists(directory)) return all;

        foreach (var path in Directory.EnumerateFiles(directory, Prefix + "*.png"))
        {
            if (IdOf(Path.GetFileName(path)) is { } id) all[id] = path;
        }

        return all;
    }

    /// <summary>Keeps the picture (PNG) for the person, in place of any earlier one, and returns its file.</summary>
    public string Save(int personId, ReadOnlySpan<byte> png)
    {
        if (png.IsEmpty) throw new ArgumentException("There is no picture to keep.", nameof(png));

        var earlier = All().GetValueOrDefault(personId);
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"{Prefix}{Id(personId)}_{Guid.NewGuid():N}.png");
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(png);
        }

        // A crash before this line leaves only the temp file, never a half picture under the final name.
        File.Move(temp, path);
        if (earlier is not null) TryDelete(earlier);
        return path;
    }

    /// <summary>Removes the person's picture, so the source's photo shows again.</summary>
    /// <exception cref="IOException">The file is in use.</exception>
    public void Delete(int personId)
    {
        if (All().GetValueOrDefault(personId) is { } path) File.Delete(path);
    }

    // An earlier picture that can't be removed costs only its space. All() may list it until then.
    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }

    // OMDb's made-up ids are negative, which a file name takes as it is.
    private static string Id(int personId) => personId.ToString(CultureInfo.InvariantCulture);

    // "person123_<32 hex>.png" → 123.
    private static int? IdOf(string name)
    {
        var cut = name.IndexOf('_', StringComparison.Ordinal);
        return cut > Prefix.Length
               && int.TryParse(name.AsSpan(Prefix.Length, cut - Prefix.Length), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
    }
}
