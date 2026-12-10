using System.Globalization;
using System.Text.RegularExpressions;

namespace ReelCabin.Core.Updates;

/// <summary>A release's version, such as 0.2.0-beta, ordered as semantic versioning orders them.</summary>
internal sealed partial record ReleaseVersion(int Major, int Minor, int Patch, string? PreRelease)
{
    /// <summary>Reads "0.2.0-beta" or the tag "v0.2.0-beta". Build metadata after a plus is ignored. Null for anything else.</summary>
    public static ReleaseVersion? Parse(string? text)
    {
        if (text is null || Pattern().Match(text) is not { Success: true } match) return null;

        return new ReleaseVersion(Number(match, "major"), Number(match, "minor"), Number(match, "patch"),
            match.Groups["pre"] is { Success: true } pre ? pre.Value : null);

        static int Number(Match match, string group) => int.Parse(match.Groups[group].Value, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    public static IComparer<ReleaseVersion> Order { get; } = Comparer<ReleaseVersion>.Create(Compare);

    public bool IsNewerThan(ReleaseVersion other) => Compare(this, other) > 0;

    // Above zero when the first is the later.
    private static int Compare(ReleaseVersion first, ReleaseVersion second)
    {
        var numbers = (first.Major, first.Minor, first.Patch).CompareTo((second.Major, second.Minor, second.Patch));
        if (numbers != 0) return numbers;

        // A release comes after its own pre-releases.
        return (first.PreRelease, second.PreRelease) switch
        {
            (null, null) => 0,
            (null, _) => 1,
            (_, null) => -1,
            var (mine, theirs) => ComparePreRelease(mine.Split('.'), theirs.Split('.')),
        };
    }

    // Part by part: numbers as numbers and ahead of words, and with all else equal the longer one is later.
    private static int ComparePreRelease(string[] mine, string[] theirs)
    {
        foreach (var (a, b) in mine.Zip(theirs))
        {
            var aIsNumber = long.TryParse(a, NumberStyles.None, CultureInfo.InvariantCulture, out var aNumber);
            var bIsNumber = long.TryParse(b, NumberStyles.None, CultureInfo.InvariantCulture, out var bNumber);
            var order = (aIsNumber, bIsNumber) switch
            {
                (true, true) => aNumber.CompareTo(bNumber),
                (true, false) => -1,
                (false, true) => 1,
                _ => string.CompareOrdinal(a, b),
            };
            if (order != 0) return order;
        }

        return mine.Length.CompareTo(theirs.Length);
    }

    // The tag goes into a link, so nothing but these characters gets through.
    [GeneratedRegex(@"\Av?(?<major>[0-9]{1,9})\.(?<minor>[0-9]{1,9})\.(?<patch>[0-9]{1,9})(-(?<pre>[0-9A-Za-z.-]{1,64}))?(\+[0-9A-Za-z.-]*)?\z",
        RegexOptions.ExplicitCapture, matchTimeoutMilliseconds: 1000)]
    private static partial Regex Pattern();
}
